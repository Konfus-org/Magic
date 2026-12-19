using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Magic.Debugging;
using Magic.Files;
using Magic.Utils;

namespace Magic.Projects;

/// <summary>
/// The code of a run: it loads the code of the gems and the project, watches it for builds, and finds the types that
/// a file names, such as a component's struct.
/// </summary>
/// <remarks>
/// Each run makes one, and disposing it unloads the code of the run. <see cref="Get{T}"/> finds a type of Core's code,
/// or of code that a gem or the project registered, on any thread.
/// </remarks>
public sealed class Assemblies : Disposable
{
    // A build writes a gem and its dependencies in turn, so the restart waits until the code is left alone this long.
    private static readonly TimeSpan _settleTime = TimeSpan.FromSeconds(1);

    private static ImmutableArray<Assembly> _assemblies = [typeof(Assemblies).Assembly];

    // Replaced whole on the game thread, and read whole on any thread.
    private static FrozenDictionary<string, ImmutableArray<Type>> _byName = Index(_assemblies);

    // What Get<T> found, for each index of the types.
    private static readonly ConditionalWeakTable<
        FrozenDictionary<string, ImmutableArray<Type>>,
        ConcurrentDictionary<(Type, string), Result<Type>>
    > _answers = [];

    private readonly IFileSystem _files;

    private readonly Dictionary<string, CodeLoadContext> _contexts = [with(StringComparer.OrdinalIgnoreCase)];

    // When a watch last saw a build write code of the run, or 0. The watches write it from their threads.
    private long _buildTimestamp;

    internal Assemblies(IFileSystem files)
    {
        _files = files;

        // Tracked first, so it runs after the watches that a later Add tracks.
        Track(Unload);
    }

    // True when a build wrote code of the run and then left it alone, so the run must restart on the new code.
    internal bool IsBuilt
    {
        get
        {
            long built = Volatile.Read(ref _buildTimestamp);

            return built != 0 && Stopwatch.GetElapsedTime(built) >= _settleTime;
        }
    }

    /// <summary>
    /// Gets the one <typeparamref name="T"/> named <paramref name="name"/>, or why not when none or more than one is
    /// loaded.
    /// </summary>
    public static Result<Type> Get<T>(string name)
    {
        FrozenDictionary<string, ImmutableArray<Type>> index = Volatile.Read(ref _byName);

        // The answers belong to this index, so a registered or unloaded assembly drops them with it.
        ConcurrentDictionary<(Type, string), Result<Type>> found = _answers.GetValue(index, _ => new());

        return found.GetOrAdd((typeof(T), name), key => Find(index, key.Item1, key.Item2));
    }

    /// <summary>
    /// Every <typeparamref name="T"/> that the loaded code declares, in the order of their names.
    /// </summary>
    public static ImmutableArray<Type> GetAll<T>() =>
        [
            .. Volatile
                .Read(ref _byName)
                .Values.SelectMany(named => named)
                .Where(type => typeof(T).IsAssignableFrom(type) && !type.IsAbstract)
                .OrderBy(type => type.Name, StringComparer.Ordinal),
        ];

    // Call it on the game thread. Dispose the subscription, or the code cannot unload.
    internal static Subscription Register(Assembly assembly)
    {
        _assemblies = _assemblies.Add(assembly);
        Volatile.Write(ref _byName, Index(_assemblies));

        return new Subscription(() =>
        {
            _assemblies = _assemblies.Remove(assembly);
            Volatile.Write(ref _byName, Index(_assemblies));
        });
    }

    // Nothing loads until Load or a reference. Add all the code before any loads, so each finds what it references.
    internal void Add(string path)
    {
        string name = Path.GetFileNameWithoutExtension(path);
        _contexts[name] = new CodeLoadContext(path, _files, _contexts);
        Result<IDisposable> watched = _files.Watch(
            IFileSystem.GetParent(path),
            "*.dll",
            _ => Volatile.Write(ref _buildTimestamp, Stopwatch.GetTimestamp())
        );
        if (watched.Ok)
            _ = Track(watched.Value);
        else
            Log.Warn($"{name} is not watched, so a build of it won't restart the run: {watched.Error}");
    }

    internal bool Has(string name) => _contexts.ContainsKey(name);

    internal Result<Assembly> Load(string name) => _contexts[name].LoadCode();

    private static Result<Type> Find(FrozenDictionary<string, ImmutableArray<Type>> index, Type wanted, string name)
    {
        ImmutableArray<Type> named = index.GetValueOrDefault(name, []);
        ImmutableArray<Type> matching = named.RemoveAll(type => !wanted.IsAssignableFrom(type));

        return matching.Length switch
        {
            1 => Result.Success(matching[0]),
            0 => Result.Failure($"no code loaded declares a {wanted.Name} named {name}."),
            _ => Result.Failure(
                $"more than one {wanted.Name} is named {name}: "
                    + $"{string.Join(", ", matching.Select(type => type.FullName))}."
            ),
        };
    }

    private static FrozenDictionary<string, ImmutableArray<Type>> Index(ImmutableArray<Assembly> assemblies)
    {
        Dictionary<string, ImmutableArray<Type>> byName = [with(StringComparer.Ordinal)];
        foreach (Assembly assembly in assemblies)
        {
            foreach (Type type in assembly.GetLoadableTypes())
            {
                if (!type.IsNested)
                    byName[type.Name] = byName.GetValueOrDefault(type.Name, []).Add(type);
            }
        }

        return byName.ToFrozenDictionary(StringComparer.Ordinal);
    }

    // Runs after the watches end. Dispose this object after the gems, which use the code.
    private void Unload()
    {
        foreach (CodeLoadContext context in _contexts.Values)
        {
            context.Unload();
        }

        _contexts.Clear();
    }
}

internal static class AssemblyExtensions
{
    extension(Assembly assembly)
    {
        // The value of <AssemblyMetadata Include="key">, or null when it is missing or empty.
        public string? GetMetadata(string key)
        {
            foreach (AssemblyMetadataAttribute metadata in assembly.GetCustomAttributes<AssemblyMetadataAttribute>())
            {
                if (
                    string.Equals(metadata.Key, key, StringComparison.Ordinal)
                    && metadata.Value is { Length: > 0 } value
                )
                    return value;
            }

            return null;
        }

        internal Type[] GetLoadableTypes()
        {
            try
            {
                return assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException ex)
            {
                return [.. ex.Types.OfType<Type>()];
            }
        }
    }
}
