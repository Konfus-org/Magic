using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using Magic.Debugging;
using Magic.Files;
using Magic.Projects;
using Magic.Utils;

namespace Magic.Development;

/// <summary>
/// Where the code of one gem or project loads from its folder: its assembly and its NuGet and native dependencies.
/// </summary>
/// <remarks>
/// <para>
/// Magic and the framework come from the host, so all gems share one <see cref="GemDescription"/>, and two gems can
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
    // Loaded one time for all gems and never freed. Two copies would each keep their own state, such as a window.
    // The Lazy of a name loads it one time, also when two gems ask for it at the same time.
    private static readonly ConcurrentDictionary<string, Lazy<nint>> _natives = new(StringComparer.Ordinal);

    private readonly string _path;

    private readonly IFileSystem _files;

    private readonly AssemblyDependencyResolver _resolver;

    // The contexts of all the code of the run, this one included.
    private readonly IReadOnlyDictionary<string, CodeLoadContext> _code;

    internal CodeLoadContext(string path, IFileSystem files, IReadOnlyDictionary<string, CodeLoadContext> code)
        : base(Path.GetFileNameWithoutExtension(path), isCollectible: true)
    {
        _path = path;
        _files = files;
        _code = code;
        _resolver = new AssemblyDependencyResolver(path);

        // A static method, so the handler keeps no reference to the code.
        Unloading += LogUnloaded;
    }

    // Loads its own assembly on the first call.
    internal Result<Assembly> LoadCode()
    {
        foreach (Assembly loaded in Assemblies)
        {
            if (string.Equals(loaded.GetName().Name, Name, StringComparison.OrdinalIgnoreCase))
                return Result.Success(loaded);
        }

        return LoadFromBytes(_path);
    }

    protected override Assembly? Load(AssemblyName assemblyName)
    {
        if (assemblyName.Name is { } name && _code.TryGetValue(name, out CodeLoadContext? code))
            return Resolve(code.LoadCode(), name);

        // An assembly that the host carries comes from the host, so that the code and Core share its types: Core's API
        // takes System.CommandLine's Command from a gem, and a gem's own copy of it is a different type. A gem that
        // asks for a newer version than the host carries keeps its own copy.
        if (IsCarried(assemblyName))
            return null;

        return _resolver.ResolveAssemblyToPath(assemblyName) is { } path ? Resolve(LoadFromBytes(path), path) : null;
    }

    protected override nint LoadUnmanagedDll(string unmanagedDllName)
    {
        if (!_natives.TryGetValue(unmanagedDllName, out Lazy<nint>? native))
        {
            // Nothing is kept for a name that this code does not carry, as the code of another gem can carry it.
            string? path = _resolver.ResolveUnmanagedDllToPath(unmanagedDllName) ?? FindCarried(unmanagedDllName);
            if (path is null)
                return 0;

            native = _natives.GetOrAdd(unmanagedDllName, _ => new Lazy<nint>(() => LoadNative(unmanagedDllName, path)));
        }

        try
        {
            return native.Value;
        }
        catch
        {
            // A Lazy keeps what it threw. Without it, the next call tries again.
            _natives.TryRemove(KeyValuePair.Create(unmanagedDllName, native));

            throw;
        }
    }

    private static void LogUnloaded(AssemblyLoadContext context) => Log.Info($"{context.Name} unloaded.");

    private static Assembly? Resolve(Result<Assembly> loaded, string what)
    {
        if (loaded.Ok)
            return loaded.Value;

        Log.Error($"{what} could not be loaded: {loaded.Error}");

        return null;
    }

    private nint LoadNative(string name, string path)
    {
        Log.Verbose($"Native library {name} loads from {path}.");

        return LoadUnmanagedDllFromPath(path);
    }

    private bool IsCarried(AssemblyName asked)
    {
        string carried = IFileSystem.Combine(Folders.Install, asked.Name + ".dll");

        return asked.Name is not null
            && _files.FileExists(carried)
            && AssemblyName.GetAssemblyName(carried).Version >= (asked.Version ?? new Version());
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
            IFileSystem.GetParent(_path),
            "runtimes",
            RuntimeInformation.RuntimeIdentifier,
            "native"
        );
        if (!_files.DirectoryExists(folder))
            return null;

        Result<string[]> found = _files.EnumerateFiles(folder, "*", recursive: false);
        if (!found.Ok)
            return null;

        string extension =
            OperatingSystem.IsWindows() ? ".dll"
            : OperatingSystem.IsMacOS() ? ".dylib"
            : ".so";

        return FindFirst(name) ?? FindFirst("lib" + name);

        string? FindFirst(string stem) =>
            found
                .Value.Where(file =>
                    string.Equals(Path.GetFileNameWithoutExtension(file), stem, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(Path.GetExtension(file), extension, StringComparison.OrdinalIgnoreCase)
                )
                .Min(StringComparer.Ordinal);
    }
}
