using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq;
using System.Reflection;
using Magic.Debugging;
using Magic.Files;
using Magic.Projects;
using Magic.Utils;

namespace Magic.Development;

/// <summary>
/// Loads the code of the gems that a project lists, in development, and gets what each gem's registration gives,
/// without making the gems.
/// </summary>
/// <remarks>
/// A gem's assembly carries a <see cref="GemEntryAttribute"/>, which the build writes. A gem that a listed gem needs
/// loads too. A gem that cannot be found or registered is logged, and the others go on without it.
/// </remarks>
internal static class GemRegistry
{
    // Returns the gems in the order to make them: the listed gems, then the project's code, which is a gem too. A gem
    // comes after the listed gems that its code references. It also returns the code of the run by its name: the
    // caller unloads each one after the gems end, and a build of the code changes nothing until the next run.
    public static (List<RegisteredGem> Gems, Dictionary<string, CodeLoadContext> Code) Register(
        IFileSystem files,
        ImmutableArray<string> listed,
        string? projectCode
    )
    {
        // Nothing loads until a gem is read or referenced, and all the listed code joins before any loads, so each
        // finds what it references.
        Dictionary<string, CodeLoadContext> code = [with(StringComparer.OrdinalIgnoreCase)];
        if (listed.Any())
            Log.Info($"Loading {string.Join(", ", listed)}.");

        // Add each listed gem's code before any loads, so a gem's code finds a gem it references in any list order.
        List<(string Name, string Wanted, string Path)> named = [];
        HashSet<string> names = [with(StringComparer.OrdinalIgnoreCase)];
        foreach (string listing in listed)
        {
            // A listing is the gem's name, then optionally @ and the version it must have.
            int at = listing.IndexOf('@', StringComparison.Ordinal);
            string name = at < 0 ? listing : listing[..at];
            if (!names.Add(name))
            {
                Log.Error($"Gem {name} is listed twice; it is made once.");
                continue;
            }

            string path = GetPath(name);
            if (!files.FileExists(path))
            {
                Log.Error($"Gem {name} was not found: there is no {path}.");
                continue;
            }

            code[name] = new CodeLoadContext(path, files, code);
            named.Add((name, at < 0 ? string.Empty : listing[(at + 1)..], path));
        }

        // The project's code comes after the listed gems, so a listed gem that it uses is made before it.
        if (projectCode is not null)
        {
            string name = System.IO.Path.GetFileNameWithoutExtension(projectCode);
            if (names.Add(name))
            {
                code[name] = new CodeLoadContext(projectCode, files, code);
                named.Add((name, string.Empty, projectCode));
            }
            else
            {
                Log.Error($"The project's code is named {name}, as a gem that the project lists; it is not loaded.");
            }
        }

        // A gem that a gem needs and the project does not list joins the end of the list, and the sort puts it before
        // the gems that need it. Find adds its code before it reads the gem that needs it.
        List<RegisteredGem> registered = [];
        for (int i = 0; i < named.Count; i++)
        {
            (string name, string wanted, string path) = named[i];
            Result<RegisteredGem> found = Find(code, files, name, path, path == projectCode);
            if (!found.Ok)
            {
                Log.Error(found.Error);
                continue;
            }

            RegisteredGem gem = found.Value;
            foreach (string need in gem.References)
            {
                if (names.Add(need))
                {
                    Log.Info($"Loading {need}, which {gem.Name} needs.");
                    named.Add((need, string.Empty, GetPath(need)));
                }
            }

            if (wanted.Length > 0 && !IsVersion(gem.Version, wanted))
            {
                Log.Error($"Gem {name} is {gem.Version.ToString(3)}, but the project asks for {wanted}.");
                continue;
            }

            registered.Add(gem);
        }

        // Sort each gem after the gems its code references. A gem in a cycle, or one that needs it, is logged and left
        // out. The gems whose parts a gem takes are made before it when it is made, in any order.
        Dictionary<string, RegisteredGem> byName = registered.ToDictionary(
            gem => gem.Name,
            StringComparer.OrdinalIgnoreCase
        );
        List<RegisteredGem> sorted = [];
        HashSet<RegisteredGem> placed = [];
        HashSet<RegisteredGem> refused = [];
        HashSet<RegisteredGem> visiting = [];
        foreach (RegisteredGem gem in registered)
        {
            Place(gem);
        }

        return (sorted, code);

        bool Place(RegisteredGem gem)
        {
            if (placed.Contains(gem))
                return true;

            // A gem visited again before it is placed is in a cycle; the gem that needs it says so.
            if (refused.Contains(gem) || !visiting.Add(gem))
                return false;

            foreach (string name in gem.References)
            {
                RegisteredGem? need = byName.GetValueOrDefault(name);
                if (need == gem || (need is not null && Place(need)))
                    continue;

                string why =
                    need is not null && visiting.Contains(need) ? "which needs it: a cycle" : "which was not made";
                Log.Error($"Gem {gem.Name} was not made: it needs {name}, {why}.");
                visiting.Remove(gem);
                refused.Add(gem);
                return false;
            }

            visiting.Remove(gem);
            placed.Add(gem);
            sorted.Add(gem);
            return true;
        }
    }

    private static string GetPath(string name) => IFileSystem.Combine(Folders.Gems, name, name + ".dll");

    // The project's code is a gem whose assets are the project's folder, which the run already reads first, so it has
    // no folder of its own assets.
    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "Whatever a gem's registration throws, it is logged and the gem is not made; the others go on."
    )]
    [SuppressMessage(
        "ApiDesign",
        "RS0030:Do not use banned APIs",
        Justification = "The development loader is the one place that loads code and reads an attribute."
    )]
    private static Result<RegisteredGem> Find(
        Dictionary<string, CodeLoadContext> code,
        IFileSystem files,
        string name,
        string path,
        bool isProject
    )
    {
        string what = isProject ? "The project's code" : $"Gem {name}";
        Result<Assembly> loaded = code[name].LoadCode();
        if (!loaded.Ok)
            return Result.Failure($"{what} could not be loaded from {path}: {loaded.Error}");

        // A referenced assembly named like a listed gem is that gem. One named like a gem beside Magic, and not in this
        // gem's folder, is a gem that this one needs, which loads with it. So are the gems that its entry names, which
        // its code may not reference.
        Assembly assembly = loaded.Value;
        string folder = IFileSystem.GetParent(path);
        List<string> references = [];
        foreach (AssemblyName reference in assembly.GetReferencedAssemblies())
        {
            if (reference.Name is not { } referenced)
                continue;

            bool isCarried = files.FileExists(IFileSystem.Combine(folder, referenced + ".dll"));
            if (code.ContainsKey(referenced) || (!isCarried && Need(referenced)))
                references.Add(referenced);
        }

        // The project's code needs a Registration class only to register something, such as its scripts.
        GemEntryAttribute? entry = assembly.GetCustomAttribute<GemEntryAttribute>();
        if (entry is null && !isProject)
            return Result.Failure($"{what} has no gem entry, which the build writes from its Registration.Register.");

        foreach (string need in entry?.Needs ?? [])
        {
            if (!code.ContainsKey(need) && !Need(need))
                return Result.Failure($"{what} was not made: it needs {need}, which is not beside Magic.");

            if (!references.Contains(need))
                references.Add(need);
        }

        GemDescription given;
        try
        {
            given = entry is null ? new GemDescription(name) : GemDescription.Describe(name, entry.Register);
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
            new RegisteredGem(name, author, description, version, given, references, hasResources ? resources : null)
        );

        // Adds the code of the gem beside Magic named need, so the gem that needs it finds it; false when there is
        // none.
        bool Need(string need)
        {
            string needed = GetPath(need);
            if (!files.FileExists(needed))
                return false;

            code[need] = new CodeLoadContext(needed, files, code);

            return true;
        }
    }

    // The version must match each part that the wanted text gives, as 1, 1.2 or 1.2.3.
    private static bool IsVersion(Version version, string wanted)
    {
        ReadOnlySpan<int> parts = [version.Major, version.Minor, version.Build, version.Revision];
        string[] asked = wanted.Split('.');
        if (asked.Length > parts.Length)
            return false;

        for (int i = 0; i < asked.Length; i++)
        {
            bool isNumber = int.TryParse(asked[i], NumberStyles.None, CultureInfo.InvariantCulture, out int part);
            if (!isNumber || part != parts[i])
                return false;
        }

        return true;
    }
}
