using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using Magic.Debugging;
using Magic.Files;
using Magic.Gem;
using Magic.Projects;
using Magic.Utils;

namespace Magic.Development;

/// <summary>
/// Gives each run its gems, each made new: the linked gems, else the gems of the project, loaded from disk.
/// </summary>
/// <remarks>
/// A load from disk is what lets a restart run the code of a gem as it was built last.
/// </remarks>
internal sealed class GemLoader(IFileSystem files, Folders folders, IReadOnlyList<Func<LoadedGem>>? linked)
{
    // A library is never freed, so the libraries outlast the runs.
    private readonly NativeLibraries _natives = new();

    private readonly NativePlatform _platform = new(
        RuntimeInformation.RuntimeIdentifier,
        OperatingSystem.IsWindows() ? ".dll"
            : OperatingSystem.IsMacOS() ? ".dylib"
            : ".so"
    );

    // Loads the code of the gems that a project lists, and gets what each gem registers, without making the gems.
    // A gem's assembly carries a GemEntryAttribute, which the build writes. A gem that a listed gem needs loads too.
    // A gem that cannot be found or registered is logged, and the others go on without it.
    //
    // The project's code is a gem too. The caller unloads each code after the gems end, and a build of the code changes
    // nothing until the next run.
    public static (List<LoadedGem> Gems, Dictionary<string, CodeLoadContext> Code) LoadCode(
        IFileSystem files,
        Folders folders,
        NativeLibraries natives,
        NativePlatform platform,
        Func<string, CodeDependencies> readDependencies,
        ImmutableArray<string> listed,
        string? projectCode,
        Log log
    )
    {
        // Nothing loads until a gem is read or referenced, and all the listed code joins before any loads, so each
        // finds what it references.
        Dictionary<string, CodeLoadContext> code = [with(StringComparer.OrdinalIgnoreCase)];
        if (listed.Any())
            log.Info($"Loading {string.Join(", ", listed)}.");

        List<LoadedGem> gems = GemOrder.Resolve(
            listed,
            projectCode is null ? null : System.IO.Path.GetFileNameWithoutExtension(projectCode),
            Add,
            name => LoadGem(code, files, need => Add(need, false).Ok, name, code[name].CodePath == projectCode),
            log
        );

        return (gems, code);

        // Adds the code of the gem beside Magic, or of the project, so that the code that needs it finds it.
        Result Add(string name, bool isProject)
        {
            string path =
                isProject && projectCode is not null
                    ? projectCode
                    : IFileSystem.Combine(folders.Gems, name, name + ".dll");
            if (!files.FileExists(path))
                return Result.Failure($"there is no {path}.");

            code[name] = new CodeLoadContext(path, files, folders, natives, platform, readDependencies, code, log);

            return Result.Success();
        }
    }

    // The project's code is a gem too, made after the gems that the project lists.
    public LoadedGems Load(Project project, Log log)
    {
        if (linked is not null)
            return new LoadedGems([.. linked.Select(static create => create())], static () => { });

        (List<LoadedGem> gems, Dictionary<string, CodeLoadContext> code) = LoadCode(
            files,
            folders,
            _natives,
            _platform,
            CodeDependencies.Read,
            project.Gems,
            project.FindCodePath(files, folders),
            log
        );

        return new LoadedGems(
            gems,
            () =>
            {
                foreach (CodeLoadContext context in code.Values)
                {
                    context.Unload();
                }
            }
        );
    }

    // Loads the code of name, and adds each gem that it needs with addNeed, which gives false when there is none beside
    // Magic. The project's code is a gem whose assets are the project's folder, which the run already reads first, so it
    // has no folder of its own assets.
    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "Whatever a gem's registration throws is logged, and the gem does not start; the others go on."
    )]
    [SuppressMessage(
        "ApiDesign",
        "RS0030:Do not use banned APIs",
        Justification = "The development loader is the one place that loads code and reads an attribute."
    )]
    private static Result<LoadedGem> LoadGem(
        Dictionary<string, CodeLoadContext> code,
        IFileSystem files,
        Func<string, bool> addNeed,
        string name,
        bool isProject
    )
    {
        string what = isProject ? "The project's code" : $"Gem {name}";
        string path = code[name].CodePath;
        Result<Assembly> loaded = code[name].LoadCode();
        if (!loaded.Ok)
            return Result.Failure($"{what} was not loaded from {path}: {loaded.Error}");

        // A referenced assembly is a gem when it is named like a listed gem, or like a gem beside Magic and is not in
        // this gem's folder. The gems that its entry names join after, because its code may not reference them.
        Assembly assembly = loaded.Value;
        string folder = IFileSystem.GetParent(path);
        List<string> references = [];
        foreach (AssemblyName reference in assembly.GetReferencedAssemblies())
        {
            if (reference.Name is not { } referenced)
                continue;

            bool isCarried = files.FileExists(IFileSystem.Combine(folder, referenced + ".dll"));
            if (code.ContainsKey(referenced) || (!isCarried && addNeed(referenced)))
                references.Add(referenced);
        }

        // The project's code needs a Registration class only to register something, such as its scripts.
        GemEntryAttribute? entry = assembly.GetCustomAttribute<GemEntryAttribute>();
        if (entry is null && !isProject)
            return Result.Failure($"{what} has no gem entry, which the build writes from its Registration.Register.");

        foreach (string need in entry?.Needs ?? [])
        {
            if (!code.ContainsKey(need) && !addNeed(need))
                return Result.Failure($"{what} was not started: it needs {need}, which is not beside Magic.");

            if (!references.Contains(need))
                references.Add(need);
        }

        GemRegistration registration = new(name);
        try
        {
            entry?.Register(registration);
        }
        catch (Exception ex)
        {
            return Result.Failure($"{what} was not registered: {ex}");
        }

        string author = assembly.GetCustomAttribute<AssemblyCompanyAttribute>()?.Company ?? name;
        string description = assembly.GetCustomAttribute<AssemblyDescriptionAttribute>()?.Description ?? string.Empty;
        Version version = assembly.GetName().Version ?? new Version(1, 0, 0);

        string resources = entry?.Resources ?? IFileSystem.Combine(folder, "Resources");
        bool hasResources = !isProject && files.DirectoryExists(resources);

        return Result.Success(
            new LoadedGem(name, author, description, version, registration, references, hasResources ? resources : null)
        );
    }
}
