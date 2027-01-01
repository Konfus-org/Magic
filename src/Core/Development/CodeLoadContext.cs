using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using Magic.Debugging;
using Magic.Files;
using Magic.Gem;
using Magic.Utils;

namespace Magic.Development;

/// <summary>
/// Where the code of one gem or project loads from its folder: its assembly and its NuGet and native dependencies.
/// </summary>
/// <remarks>
/// <para>
/// Magic and the framework come from the host, so all gems share one <see cref="GemRegistration"/>, and two gems can
/// carry different versions of one package. Other code of the run that it references, such as a listed gem, comes from
/// that code's own context, so both see one set of its types.
/// </para>
/// <para>
/// A native library is found through the dependency file, else under <c>runtimes/&lt;rid&gt;/native/</c>. Managed
/// assemblies are read into memory, so a build can replace their files while the code runs.
/// </para>
/// <para>
/// It is collectible: it unloads when nothing refers to its types, or after
/// <see cref="AssemblyLoadContext.Unload"/>.
/// </para>
/// </remarks>
[SuppressMessage(
    "ApiDesign",
    "RS0030:Do not use banned APIs",
    Justification = "The development loader is the one place that loads code and reads an attribute."
)]
internal sealed class CodeLoadContext : AssemblyLoadContext
{
    private readonly IFileSystem _files;

    private readonly Folders _folders;

    // The host's, so a library loads one time for all gems of all runs.
    private readonly NativeLibraries _natives;

    private readonly NativePlatform _platform;

    private readonly Func<string, CodeDependencies> _readDependencies;

    // The contexts of all the code of the run, this one included.
    private readonly IReadOnlyDictionary<string, CodeLoadContext> _code;

    private readonly Log _log;

    // Null until its own assembly loads, which asks for the first dependency.
    private CodeDependencies? _dependencies;

    internal CodeLoadContext(
        string path,
        IFileSystem files,
        Folders folders,
        NativeLibraries natives,
        NativePlatform platform,
        Func<string, CodeDependencies> readDependencies,
        IReadOnlyDictionary<string, CodeLoadContext> code,
        Log log
    )
        : base(Path.GetFileNameWithoutExtension(path), isCollectible: true)
    {
        CodePath = path;
        _files = files;
        _folders = folders;
        _natives = natives;
        _platform = platform;
        _code = code;
        _log = log;
        _readDependencies = readDependencies;

        // It takes only the log, so the handler keeps no reference to the code.
        Unloading += context => LogUnloaded(context, log);
    }

    // The path of its own assembly.
    internal string CodePath { get; }

    // Loads its own assembly on the first call.
    internal Result<Assembly> LoadCode()
    {
        foreach (Assembly loaded in Assemblies)
        {
            if (string.Equals(loaded.GetName().Name, Name, StringComparison.OrdinalIgnoreCase))
                return Result.Success(loaded);
        }

        // A build that is still writing the dependency file leaves half of it.
        try
        {
            _dependencies = _readDependencies(CodePath);
        }
        catch (InvalidOperationException ex)
        {
            return Result.Failure($"its dependencies were not read: {ex.Message}");
        }

        return LoadFromBytes(CodePath);
    }

    protected override Assembly? Load(AssemblyName assemblyName)
    {
        if (assemblyName.Name is { } name && _code.TryGetValue(name, out CodeLoadContext? code))
            return Resolve(code.LoadCode(), name);

        // An assembly that the host carries comes from the host, so that the code and Core share its types: a type of
        // Core's API from a gem's own copy of the assembly is a different type. A gem that asks for a newer version
        // than the host carries keeps its own copy.
        if (IsCarried(assemblyName))
            return null;

        return _dependencies?.FindAssembly(assemblyName) is { } path ? Resolve(LoadFromBytes(path), path) : null;
    }

    protected override nint LoadUnmanagedDll(string unmanagedDllName) =>
        _natives.GetOrLoad(unmanagedDllName, name => _dependencies?.FindLibrary(name) ?? FindCarried(name), LoadNative);

    private static void LogUnloaded(AssemblyLoadContext context, Log log) => log.Info($"Unloaded {context.Name}.");

    private Assembly? Resolve(Result<Assembly> loaded, string what)
    {
        if (loaded.Ok)
            return loaded.Value;

        _log.Error($"{what} was not loaded: {loaded.Error}");

        return null;
    }

    private nint LoadNative(string name, string path)
    {
        _log.Verbose($"Native library {name} loads from {path}.");

        return LoadUnmanagedDllFromPath(path);
    }

    private bool IsCarried(AssemblyName asked)
    {
        string carried = IFileSystem.Combine(_folders.Install, asked.Name + ".dll");

        return asked.Name is not null
            && _files.FileExists(carried)
            && ReadVersion(carried) is { } version
            && version >= (asked.Version ?? new Version());
    }

    // The version of the assembly at path, or null when the file cannot be read or holds no assembly.
    private Version? ReadVersion(string path)
    {
        Result<byte[]> image = _files.ReadBytes(path);
        if (!image.Ok)
        {
            _log.Error($"The version of {path} was not read: {image.Error}");

            return null;
        }

        using PEReader reader = new(ImmutableCollectionsMarshal.AsImmutableArray(image.Value));

        try
        {
            return reader.HasMetadata ? reader.GetMetadataReader().GetAssemblyDefinition().Version : null;
        }
        catch (BadImageFormatException ex)
        {
            _log.Error($"The version of {path} was not read, as the file is damaged: {ex.Message}");

            return null;
        }
    }

    // LoadFromAssemblyPath locks the file on Windows while the gem runs, so a build could not write the new code.
    private Result<Assembly> LoadFromBytes(string path)
    {
        Result<byte[]> assembly = _files.ReadBytes(path);
        if (!assembly.Ok)
            return Result.Failure(assembly.Error);

        using MemoryStream image = new(assembly.Value);
        Result<byte[]> symbols = _files.ReadBytes(Path.ChangeExtension(path, ".pdb"));
        using MemoryStream? pdb = symbols.Ok ? new MemoryStream(symbols.Value) : null;

        // A build that is still writing the file leaves a half image.
        try
        {
            return Result.Success(LoadFromStream(image, pdb));
        }
        catch (Exception ex) when (ex is BadImageFormatException or FileLoadException or IOException)
        {
            return Result.Failure(ex.Message);
        }
    }

    // Looks in runtimes/<rid>/native/ beside the assembly, with or without the Unix lib prefix. The disk lists files in
    // no fixed order. So the name as the code asked for it wins over the one with the prefix, as the closer match, and
    // only a file with the library extension of this system counts, so that symbols or a static library beside it are
    // not taken. Of two such files, the first by ordinal order wins.
    private string? FindCarried(string name)
    {
        string folder = IFileSystem.Combine(
            IFileSystem.GetParent(CodePath),
            "runtimes",
            _platform.RuntimeIdentifier,
            "native"
        );
        if (!_files.DirectoryExists(folder))
            return null;

        Result<string[]> found = _files.EnumerateFiles(folder, "*", recursive: false);
        if (!found.Ok)
            return null;

        return FindFirst(name) ?? FindFirst("lib" + name);

        string? FindFirst(string stem) =>
            found
                .Value.Where(file =>
                    string.Equals(Path.GetFileNameWithoutExtension(file), stem, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(
                        Path.GetExtension(file),
                        _platform.LibraryExtension,
                        StringComparison.OrdinalIgnoreCase
                    )
                )
                .Min(StringComparer.Ordinal);
    }
}
