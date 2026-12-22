using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.IO.Hashing;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using Magic.Debugging;
using Magic.Events;
using Magic.Files;
using Magic.Media.Pipeline;
using Magic.Projects;
using Magic.Threading;
using Magic.Utils;

namespace Magic.Media;

/// <summary>
/// Finds, loads and reloads the assets that the files under the asset directories describe. Any thread.
/// </summary>
/// <remarks>
/// <para>
/// The asset directories are the project's folder, then each gem's <c>Resources/</c>, then Magic's built-in one. A file
/// is an asset when a <c>.meta</c> sidecar is beside it. The sidecar holds the id that a <see cref="AssetHandle{T}"/>
/// holds, and the import settings. An asset path starts with the root of its asset directory: the project's name, the
/// gem's name, or <c>Magic</c>. Then comes its path in that directory, with <c>/</c> between folders on every OS, as
/// <c>DeferredRendering/Prepass.slang</c>.
/// </para>
/// <para>
/// A gem's directory is indexed before the gem is made, so a constructor can find and load an asset. A load of a type
/// that a gem reads, asked for before that gem is made, starts when the gem registers.
/// </para>
/// <para>
/// A loaded asset stays while something holds it. When nothing holds it, the GC frees it, and the next load reads it
/// again. When a file changes, each held asset made from it is made again, and the next frame gets an
/// <see cref="AssetReloaded"/>. An asset that fails to load again keeps what loaded before.
/// </para>
/// <para>
/// A gem's <see cref="IAssetGenerator{T, TMade}"/> makes assets from each asset whose <c>.meta</c> has its tag, such as
/// <c>"tags": ["terrain"]</c>. Such a generated asset is named by its source, the tag and a name
/// (<see cref="GetGenerated{T, TMade}"/>), is kept in <see cref="BuildCache"/>, and loads, reloads and is let go as any
/// other. It has its source's tags, so it can be the source of another generated asset.
/// </para>
/// <para>
/// Each change replaces the state whole under one lock, so two calls in one frame can see different assets, but each
/// sees a whole one.
/// </para>
/// </remarks>
public sealed class Assets : Disposable
{
    /// <summary>
    /// The root of the asset paths in Magic's built-in <c>Resources/</c>.
    /// </summary>
    internal const string BuiltInRoot = "Magic";

    // Held only to swap Database, Loads and Types: never across a wait, a file read or an importer.
    private readonly Lock _gate = new();

    private readonly IFileSystem _files;

    private readonly BuildCache _buildCache;

    // What WatchFolders tells of each asset directory that is added.
    private ImmutableArray<Action<string>> _folderWatches = [];

    private readonly DirectoryListings _listings;

    private readonly SourceVersions _versions;

    // The cache writes in progress, which Dispose waits for.
    private readonly ConcurrentDictionary<Task, byte> _writes = new();

    private readonly EventCoordinator _events;

    // Its Lifetime cancels the loads in progress.
    private readonly App _app;

    /// <summary>
    /// Makes the assets with Magic's built-in folder and Core's asset types; add the rest with
    /// <see cref="AddDirectory"/> and <see cref="AddType{T}"/>.
    /// </summary>
    internal Assets(IFileSystem files, BuildCache buildCache, EventCoordinator events, App app)
    {
        _files = files;
        _buildCache = buildCache;
        _events = events;
        _app = app;
        _listings = new DirectoryListings(files);
        _versions = Track(new SourceVersions(files, buildCache));
        BuiltIn =
            BuildInfo.Resources.Length > 0
                ? BuildInfo.Resources
                : IFileSystem.Combine(AppContext.BaseDirectory, "Resources");
        AddDirectory(BuiltIn, BuiltInRoot);
        AddType<Audio>(null);
        AddType<Curve>(AssetFileFormat.Json);
        AddType<Domain>(null);
        AddType<Font>(null);
        AddType<Icon>(AssetFileFormat.Json);
        AddType<Material>(AssetFileFormat.Json);
        AddType<Model>(null);
        AddType<Prefab>(null);
        AddType<RenderTexture>(AssetFileFormat.Json);
        AddType<Script>(AssetFileFormat.Text);
        AddType<Shader>(AssetFileFormat.Text);
        AddType<Texture>(null);
    }

    /// <summary>
    /// Whether an asset was asked for and has not landed yet. Any thread.
    /// </summary>
    internal bool HasLoadsInFlight => Loads.Entries.Values.Any(entry => entry.Stage != AssetStage.Loaded);

    /// <summary>
    /// What assets there are now. Any thread reads it, and only a holder of <see cref="_gate"/> writes it.
    /// </summary>
    internal AssetDatabase Database
    {
        get => Volatile.Read(ref field);
        private set => Volatile.Write(ref field, value);
    } = AssetDatabase.Empty;

    /// <summary>
    /// What was asked for and made now. Any thread reads it, and only a holder of <see cref="_gate"/> writes it.
    /// </summary>
    internal AssetLoads Loads
    {
        get => Volatile.Read(ref field);
        private set => Volatile.Write(ref field, value);
    } = AssetLoads.Empty;

    /// <summary>
    /// The asset types and what reads, writes and preprocesses each now. Any thread reads it, and only a holder of
    /// <see cref="_gate"/> writes it.
    /// </summary>
    internal AssetTypes Types
    {
        get => Volatile.Read(ref field);
        private set => Volatile.Write(ref field, value);
    } = AssetTypes.Empty;

    /// <summary>
    /// Magic's built-in <c>Resources/</c>, where the defaults are.
    /// </summary>
    internal string BuiltIn { get; }

    /// <summary>
    /// The <typeparamref name="T"/> at <paramref name="path"/>, or none when no asset there is one.
    /// </summary>
    public AssetHandle<T> Find<T>(string path)
        where T : IAsset<T>
    {
        if (Database.Index.ByPath.TryGetValue(path, out IndexedFile? found))
            return found.Type == typeof(T).Name ? new AssetHandle<T>(found.Id) : AssetHandle<T>.None;

        ulong id = GetRegisteredId(path);

        return Loads.Registered.TryGetValue(id, out (string Path, object Asset) registered) && registered.Asset is T
            ? new AssetHandle<T>(id)
            : AssetHandle<T>.None;
    }

    /// <summary>
    /// Registers <paramref name="asset"/>, made in memory, as the asset at <paramref name="path"/> until the
    /// subscription is disposed.
    /// </summary>
    /// <remarks>
    /// It is found, named and loaded there with no disk read or write. A file with that path or its id wins. Any
    /// thread.
    /// </remarks>
    public Subscription Register<T>(string path, T asset)
        where T : IAsset<T>
    {
        ulong id = GetRegisteredId(path);
        lock (_gate)
        {
            Loads = Loads with { Registered = Loads.Registered.SetItem(id, (path, asset)) };
        }

        return new Subscription(() =>
        {
            lock (_gate)
            {
                // A later Register of the path replaced this asset, and its own subscription removes it.
                if (
                    Loads.Registered.TryGetValue(id, out (string Path, object Asset) held)
                    && held.Asset != (object)asset
                )
                    return;

                Loads = Loads with { Registered = Loads.Registered.Remove(id) };
            }
        });
    }

    /// <summary>
    /// The default asset of type <typeparamref name="T"/>, from Magic's built-in <c>Resources/</c>, when that type has
    /// one.
    /// </summary>
    /// <remarks>
    /// It is the asset named Default, of any extension, in the folder named for the type:
    /// <c>Magic/Materials/Default.mat</c>, or <c>Magic/Domains/Default/Default.domain</c> for an asset that is a folder.
    /// When the default is missing, it returns none and logs an error on each call.
    /// </remarks>
    public AssetHandle<T> GetDefault<T>()
        where T : IAsset<T>
    {
        if (Database.Index.Defaults.TryGetValue(typeof(T).Name, out IndexedFile? found))
            return new AssetHandle<T>(found.Id);

        string folder = typeof(T).Name + "s";
        Log.Error(
            $"There is no default {typeof(T).Name}: no {typeof(T).Name} is {folder}/Default or {folder}/Default/Default "
                + $"under {BuiltIn}."
        );

        return AssetHandle<T>.None;
    }

    /// <summary>
    /// The paths of the assets directly in the folder of <paramref name="file"/>, as <see cref="Find{T}"/> takes them,
    /// such as the prefabs of a domain.
    /// </summary>
    /// <remarks>
    /// Call it from the <see cref="IAssetImporter{T}"/> that makes <paramref name="file"/>. The asset is then made
    /// again when a file in the folder changes.
    /// </remarks>
    public ImmutableArray<string> GetNeighbors(AssetFile file)
    {
        string folder = AssetIndex.GetFolder(file.Path);
        lock (_gate)
        {
            AssetLoads loads = Loads;
            if (loads.Entries.TryGetValue(file.Id, out AssetEntry? entry) && !entry.Folders.Contains(folder))
            {
                Loads = loads with
                {
                    Entries = loads.Entries.SetItem(file.Id, entry with { Folders = entry.Folders.Add(folder) }),
                };
            }
        }

        return GetPaths(folder);
    }

    /// <summary>
    /// Where <paramref name="asset"/> is, as <see cref="Find{T}"/> takes it; null when no file or registered asset has
    /// its id.
    /// </summary>
    public string? GetPath<T>(AssetHandle<T> asset)
        where T : IAsset<T>
    {
        if (Database.FindFile(asset.Id) is { } found)
            return found.Path;

        return Loads.Registered.TryGetValue(asset.Id, out (string Path, object Asset) registered)
            ? registered.Path
            : null;
    }

    /// <summary>
    /// Loads the asset, or tells why it could not be loaded.
    /// </summary>
    /// <remarks>
    /// It is read on a worker now, or when the gem that reads its type registers. It is kept while a caller holds it,
    /// so each caller gets the same object; when no caller holds it, the next load reads it again. A caller that asks
    /// while the asset is made again waits for the new asset. A failed load is remembered until its file changes.
    /// <paramref name="cancel"/> stops only the wait of this caller.
    /// </remarks>
    public Task<Result<T>> LoadAsync<T>(
        AssetHandle<T> asset,
        IProgress<LoadProgress>? progress,
        CancellationToken cancel
    )
        where T : IAsset<T> => LoadAsync(asset, 0, progress, cancel);

    /// <summary>
    /// Loads <paramref name="asset"/> for an <see cref="IAssetImporter{T}"/> that makes asset
    /// <paramref name="dependent"/> (<see cref="AssetFile.Id"/>), and records that <paramref name="dependent"/> is made
    /// from it.
    /// </summary>
    /// <remarks>
    /// So <paramref name="dependent"/> is made again when <paramref name="asset"/> changes. It refuses when
    /// <paramref name="asset"/> is <paramref name="dependent"/> or is made from it, because each would wait for the
    /// other for ever.
    /// </remarks>
    public async Task<Result<T>> LoadAsync<T>(
        AssetHandle<T> asset,
        ulong dependent,
        IProgress<LoadProgress>? progress,
        CancellationToken cancel
    )
        where T : IAsset<T>
    {
        if (asset == AssetHandle<T>.None)
            return Result.Failure($"No {typeof(T).Name} was asked for: the handle is none.");

        if (
            !Database.Index.ById.ContainsKey(asset.Id)
            && Loads.Registered.TryGetValue(asset.Id, out (string Path, object Asset) registered)
            && registered.Asset is T kept
        )
            return Result.Success(kept);

        Made made = await RequestAsync(asset.Id, dependent, typeof(T), RunImportAsync<T>, progress, cancel)
            .ConfigureAwait(false);

        return made.Value.Ok ? Result.Success((T)made.Value.Value) : Result.Failure(made.Value.Error);
    }

    /// <summary>
    /// Has <paramref name="preprocessor"/> run on each asset of its type that loads from now on, and on each made
    /// again, until the subscription is disposed. Any thread.
    /// </summary>
    public Subscription Register<T, TMade>(IAssetPreprocessor<T, TMade> preprocessor)
        where T : IAsset<T>
    {
        AssetPreprocessRun run = RunAsync;
        lock (_gate)
        {
            Types = Types with
            {
                Preprocessors = Types.Preprocessors.SetItem(
                    typeof(T),
                    Types.Preprocessors.GetValueOrDefault(typeof(T), []).Add(run)
                ),
            };
        }

        return new Subscription(() =>
        {
            lock (_gate)
            {
                Types = Types with
                {
                    Preprocessors = Types.Preprocessors.SetItem(typeof(T), Types.Preprocessors[typeof(T)].Remove(run)),
                };
            }
        });

        // Caches what it makes of the asset, unless the cache has it by its id and version. The load lands after the
        // write, so a LoadPreprocessedAsync that waits for the load finds the entry.
        async Task RunAsync(ulong id, ulong version, object asset, CancellationToken cancel)
        {
            if (_buildCache.Has(id, version, preprocessor))
                return;

            TMade made = preprocessor.Preprocess((T)asset);
            await _buildCache.WriteAsync(id, version, made, preprocessor, cancel).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Has <paramref name="generator"/> make the generated assets of each asset of its type whose <c>.meta</c> has its
    /// tag, until the subscription is disposed. Any thread.
    /// </summary>
    /// <remarks>
    /// A tag that another generator has already stays with that one, and is an error.
    /// </remarks>
    public Subscription Register<T, TMade>(IAssetGenerator<T, TMade> generator)
        where T : IAsset<T>
        where TMade : IAsset<TMade>
    {
        ArgumentNullException.ThrowIfNull(generator);

        object? other;
        lock (_gate)
        {
            other = Types.Generators.GetValueOrDefault(generator.Tag);
            if (other is null)
                Types = Types with { Generators = Types.Generators.Add(generator.Tag, generator) };
        }

        if (other is not null)
        {
            Log.Error(
                $"{GemName.Of(generator.GetType())} makes the assets tagged \"{generator.Tag}\", which "
                    + $"{GemName.Of(other.GetType())} makes already, so it does not."
            );

            return new Subscription(static () => { });
        }

        return new Subscription(() =>
        {
            lock (_gate)
            {
                if (ReferenceEquals(Types.Generators.GetValueOrDefault(generator.Tag), generator))
                    Types = Types with { Generators = Types.Generators.Remove(generator.Tag) };
            }
        });
    }

    /// <summary>
    /// The asset named <paramref name="name"/> that the generator of <paramref name="tag"/> makes from
    /// <paramref name="source"/>; none when <paramref name="source"/>'s <c>.meta</c> does not have the tag, or its
    /// generator does not make a <typeparamref name="TMade"/> from a <typeparamref name="T"/>. Any thread.
    /// </summary>
    /// <remarks>
    /// It loads as any asset does, from <see cref="BuildCache"/> while its source and its generator are as they were when
    /// it was cached, and else made again. Its id comes from the source's id, the tag and the name, so the same in each
    /// run. A load of its id fails until something names it here, so a gem names each one that a save can hold as the
    /// save's domain is read (<see cref="Worlds.IHookIntoDomainLoading.OnDomainReadAsync"/>). Its path is the source's
    /// path, then <c>/</c>, the tag, <c>/</c> and the name. The source can be a generated asset too, which has the tags
    /// of its own source.
    /// </remarks>
    public AssetHandle<TMade> GetGenerated<T, TMade>(AssetHandle<T> source, string tag, string name)
        where T : IAsset<T>
        where TMade : IAsset<TMade>
    {
        ArgumentNullException.ThrowIfNull(tag);
        ArgumentNullException.ThrowIfNull(name);

        if (Database.FindFile(source.Id) is not { } file || file.Type != typeof(T).Name)
            return AssetHandle<TMade>.None;

        if (FindGenerator<T, TMade>(file, tag) is null)
            return AssetHandle<TMade>.None;

        string named = $"{tag}/{name}";
        ulong id = GetGeneratedId(source.Id, named);
        lock (_gate)
        {
            if (!Database.Generated.ContainsKey(id))
            {
                IndexedFile stand = new(id, typeof(TMade).Name, $"{file.Path}/{named}", file.File, file.Settings)
                {
                    Tags = file.Tags,
                };

                // The generator is found at each load, not kept, so a gem that reloads gives its new generator.
                GeneratedAsset generated = new(
                    stand,
                    (_, _, _, _, cancel) => GenerateAsync<T, TMade>(id, source, tag, name, cancel),
                    () =>
                        FindKnownVersion(source) is { } known
                        && Database.FindFile(source.Id) is { } found
                        && FindGenerator<T, TMade>(found, tag) is { } generator
                            ? GetGeneratedVersion(known, generator.Version)
                            : null
                );
                Database = Database with { Generated = Database.Generated.Add(id, generated) };
            }
        }

        return new AssetHandle<TMade>(id);
    }

    /// <summary>
    /// What <paramref name="preprocessor"/> made of <paramref name="asset"/>, from the cache, else made now on a worker
    /// and cached.
    /// </summary>
    public async Task<Result<TMade>> LoadPreprocessedAsync<T, TMade>(
        AssetHandle<T> asset,
        IAssetPreprocessor<T, TMade> preprocessor,
        CancellationToken cancel
    )
        where T : IAsset<T>
    {
        // The version may read and hash the file, so it is found on a worker: the caller can be the render thread.
        long start = Metrics.AssetLoadDurations.Start();
        ulong version = await Task.Run(() => GetVersion(asset), cancel).ConfigureAwait(false);
        Result<TMade> cached = await _buildCache
            .ReadAsync(asset.Id, version, preprocessor, cancel)
            .ConfigureAwait(false);
        RecordPhase(start, typeof(T).Name, "preprocessed_cache_read");
        if (cached.Ok)
            return cached;

        Result<T> loaded = await LoadAsync(asset, null, cancel).ConfigureAwait(false);
        if (!loaded.Ok)
            return Result.Failure(loaded.Error);

        // An import of the asset cached it before the load landed, under the version the load made it at: before the
        // type's importer is made, the version asked first lacks the importer's.
        version = GetVersion(asset);
        cached = await _buildCache.ReadAsync(asset.Id, version, preprocessor, cancel).ConfigureAwait(false);
        if (cached.Ok)
            return cached;

        // No import cached it: the asset loaded before the preprocessor was registered, or the write failed.
        start = Metrics.AssetLoadDurations.Start();
        TMade made = await Task.Run(() => preprocessor.Preprocess(loaded.Value), cancel).ConfigureAwait(false);
        KeepWriting(_buildCache.WriteAsync(asset.Id, version, made, preprocessor, CancellationToken.None));
        RecordPhase(start, typeof(T).Name, "preprocessed_make");

        return Result.Success(made);
    }

    /// <summary>
    /// Writes <paramref name="asset"/> to <paramref name="file"/>, a path on the machine, with no sidecar, or tells why
    /// it could not.
    /// </summary>
    /// <remarks>
    /// With no sidecar, the file is not an asset. The <see cref="IAssetExporter{T}"/> that a gem gives for the type
    /// writes it, or Core writes it for a type that it reads itself. The path ends in one of the
    /// exporter's extensions. A value that holds the default of its type is left out, unless
    /// <paramref name="includesDefaults"/> asks for every value. Any thread.
    /// </remarks>
    public async Task<Result> ExportAsync<T>(
        T asset,
        string file,
        bool includesDefaults,
        IProgress<LoadProgress>? progress,
        CancellationToken cancel
    )
        where T : IAsset<T>
    {
        ArgumentNullException.ThrowIfNull(asset);
        ArgumentNullException.ThrowIfNull(file);

        Result<ReadOnlyMemory<byte>> bytes;
        if (Types.Exporters.GetValueOrDefault(typeof(T)) is IAssetExporter<T> exporter)
        {
            if (!exporter.Extensions.Any(extension => file.EndsWith(extension, StringComparison.OrdinalIgnoreCase)))
            {
                string extensions = string.Join(", ", exporter.Extensions);

                return Result.Failure($"a {typeof(T).Name}'s file ends in one of {extensions}, not {file}.");
            }

            bytes = await exporter.ExportAsync(asset, includesDefaults, progress, cancel).ConfigureAwait(false);
        }
        else if (Types.FindFormat(typeof(T)) is { } format)
        {
            bytes = await Task.Run(() => WriteCoreFormat(asset, format, includesDefaults), cancel)
                .ConfigureAwait(false);
        }
        else
        {
            return Result.Failure($"no gem the project lists writes {typeof(T).Name}s.");
        }

        if (!bytes.Ok)
            return Result.Failure(bytes.Error);

        return await _files.WriteAsync(file, bytes.Value, cancel).ConfigureAwait(false);
    }

    /// <summary>
    /// The paths of the assets directly in <paramref name="folder"/>, as <see cref="Find{T}"/> takes them.
    /// </summary>
    public ImmutableArray<string> GetPaths(string folder) =>
        Database.Index.ByFolder.TryGetValue(folder, out ImmutableArray<string> paths) ? paths : [];

    /// <summary>
    /// The paths of the assets in <paramref name="folder"/> and every folder under it, as <see cref="Find{T}"/>
    /// takes them.
    /// </summary>
    public ImmutableArray<string> GetPathsUnder(string folder)
    {
        ImmutableArray<string>.Builder paths = ImmutableArray.CreateBuilder<string>();
        foreach ((string indexed, ImmutableArray<string> files) in Database.Index.ByFolder)
        {
            bool isUnder =
                indexed.Equals(folder, StringComparison.OrdinalIgnoreCase)
                || indexed.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase);
            if (isUnder)
                paths.AddRange(files);
        }

        return paths.ToImmutable();
    }

    /// <summary>
    /// Which make of <paramref name="asset"/> a load gets: a hash of its file, its <c>.meta</c> and its importer's
    /// version; 0 when no file has it.
    /// </summary>
    /// <remarks>
    /// Compare it with the version that an asset was loaded at to know whether to load it again.
    /// </remarks>
    public ulong GetVersion<T>(AssetHandle<T> asset)
        where T : IAsset<T>
    {
        if (FindKnownVersion(asset) is { } known)
            return known;

        if (!Database.Index.ById.TryGetValue(asset.Id, out IndexedFile? file))
            return 0;

        int importer = GetImporterVersion<T>();
        SourceVersions.Lookup lookup = _versions.Find(file.File, file.Settings, importer);
        Result<byte[]> bytes = _files.ReadBytes(file.File);
        if (!bytes.Ok)
            return 0;

        ulong version = AssetIndex.ComputeVersion(bytes.Value, file.Settings, importer);
        _versions.Remember(lookup, version);

        return version;
    }

    /// <summary>
    /// Loads every asset of a type that Magic or a gem reads, so the cache holds what each caching importer and
    /// <see cref="IAssetPreprocessor{T, TMade}"/> makes. It gives their ids, or why one could not be loaded.
    /// </summary>
    public Task<Result<ImmutableArray<ulong>>> BakeAsync(IProgress<LoadProgress>? progress, CancellationToken cancel) =>
        BakeAsync(Database.Index.ById.Values, progress, cancel);

    /// <summary>
    /// Loads the asset at <paramref name="path"/>, or each asset in the folder there and every folder under it, as
    /// <see cref="BakeAsync(IProgress{LoadProgress}?, CancellationToken)"/> loads them all.
    /// </summary>
    /// <remarks>
    /// The path is as <see cref="Find{T}"/> takes it. It fails when the path is neither an asset nor a folder that
    /// holds one.
    /// </remarks>
    public Task<Result<ImmutableArray<ulong>>> BakeAsync(
        string path,
        IProgress<LoadProgress>? progress,
        CancellationToken cancel
    )
    {
        ArgumentNullException.ThrowIfNull(path);

        AssetIndex index = Database.Index;
        if (index.ByPath.TryGetValue(path, out IndexedFile? file))
            return BakeAsync([file], progress, cancel);

        ImmutableArray<string> under = GetPathsUnder(path.TrimEnd('/'));
        if (under.IsEmpty)
        {
            return Task.FromResult<Result<ImmutableArray<ulong>>>(
                Result.Failure($"no asset is at {path}, and no folder of assets.")
            );
        }

        // A path that left the index between the two reads of it is left out.
        return BakeAsync(under.Select(index.ByPath.GetValueOrDefault).OfType<IndexedFile>(), progress, cancel);
    }

    /// <summary>
    /// Calls <paramref name="added"/> with the folder of each asset directory, now and as each one is added, until the
    /// subscription ends.
    /// </summary>
    /// <remarks>
    /// Core watches no folder: a development gem watches these, and gives what changes to <see cref="Reload"/>. A folder
    /// added while this call runs can be told two times. <paramref name="added"/> runs on the thread that adds the
    /// folder, before the folder is read.
    /// </remarks>
    public Subscription WatchFolders(Action<string> added)
    {
        ArgumentNullException.ThrowIfNull(added);
        ImmutableInterlocked.Update(ref _folderWatches, static (watches, add) => watches.Add(add), added);
        foreach (AssetDirectory directory in Database.Directories)
        {
            added(directory.Folder);
        }

        return new Subscription(() =>
            ImmutableInterlocked.Update(ref _folderWatches, static (watches, gone) => watches.Remove(gone), added)
        );
    }

    /// <summary>
    /// Reads again what changed on disk at <paramref name="files"/>, the full paths of files or folders under the asset
    /// directories, and makes again each held asset that was made from one of them. Any thread.
    /// </summary>
    /// <remarks>
    /// A change to a sidecar counts as a change to its file, and a path under no asset directory is left out. Give all
    /// the paths that changed together in one call, as each call indexes the directories again.
    /// </remarks>
    public void Reload(IReadOnlyCollection<string> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        while (true)
        {
            AssetDatabase database = Database;
            HashSet<string> touched = [with(StringComparer.OrdinalIgnoreCase)];
            foreach (string file in files)
            {
                if (database.FindDirectory(file)?.GetPath(file) is not { } path)
                    continue;

                touched.Add(
                    path.EndsWith(AssetIndex.Sidecar, StringComparison.OrdinalIgnoreCase)
                        ? path[..^AssetIndex.Sidecar.Length]
                        : path
                );
            }

            // A directory was added during the read, so read again with it.
            if (touched.Count == 0 || Reindex(database.Directories, touched))
                return;
        }
    }

    /// <summary>
    /// Loads asset <paramref name="id"/> as the type its <c>.meta</c> names, and writes it to <paramref name="file"/>
    /// as <see cref="ExportAsync{T}"/> does.
    /// </summary>
    internal async Task<Result> ExportAsync(
        ulong id,
        string file,
        bool includesDefaults,
        IProgress<LoadProgress>? progress,
        CancellationToken cancel
    )
    {
        Result<AssetType> type = FindType(id);

        return type.Ok
            ? await type.Value.Export(id, file, includesDefaults, progress, cancel).ConfigureAwait(false)
            : Result.Failure(type.Error);
    }

    /// <summary>
    /// Loads asset <paramref name="id"/> as the type its <c>.meta</c> names, or tells why it could not. Each caller
    /// gets the same object.
    /// </summary>
    internal async Task<Result<object>> LoadAsync(ulong id, IProgress<LoadProgress>? progress, CancellationToken cancel)
    {
        Result<AssetType> type = FindType(id);
        if (!type.Ok)
            return Result.Failure(type.Error);

        Made made = await RequestAsync(id, 0, type.Value.Type, type.Value.Import, progress, cancel)
            .ConfigureAwait(false);

        return made.Value;
    }

    /// <summary>
    /// Magic's default asset of the type that the extension of <paramref name="file"/> names, or why there is none.
    /// Game thread.
    /// </summary>
    internal Result<IndexedFile> FindDefaultOf(string file)
    {
        AssetIndex index = Database.Index;
        if (GetTypeOf(index, file) is not { } type)
        {
            return Result.Failure(
                $"no asset of this run has the extension of {file}, so the type of a new asset in it is not known."
            );
        }

        return index.Defaults.TryGetValue(type, out IndexedFile? found)
            ? Result.Success(found)
            : Result.Failure($"there is no default {type}: no {type} is {type}s/Default under {BuiltIn}.");
    }

    /// <summary>
    /// Writes a <c>.meta</c> for <paramref name="file"/>, and indexes the asset directories again. Game thread.
    /// </summary>
    /// <remarks>
    /// The <c>.meta</c> gets the next free id of the folder, the type of the other files with the same extension, and
    /// <paramref name="settings"/>. A file that has a <c>.meta</c> keeps it, and then settings are an error.
    /// </remarks>
    internal Result<IndexedFile> CreateSidecar(string file, JsonObject settings)
    {
        if (!_files.FileExists(file))
            return Result.Failure($"there is no file at {file}.");

        AssetDatabase database = Database;
        string sidecar = file + AssetIndex.Sidecar;
        if (_files.FileExists(sidecar))
        {
            if (settings.Count != 0)
            {
                return Result.Failure(
                    $"{sidecar} holds the import settings of {file} already, and this would write them "
                        + "again; set them in that .meta."
                );
            }

            Result<IndexedFile> held = AssetIndex.ReadSidecar(_files, sidecar, database.GetAssetPath(file), file);

            return held.Ok ? held : Result.Failure($"{sidecar} is not a sidecar, so {file} is no asset: {held.Error}");
        }

        if (GetTypeOf(database.Index, file) is not { } type)
        {
            return Result.Failure(
                $"no asset of this run has the extension of {file}, so its type is not known; give the file an "
                    + ".meta with the type itself."
            );
        }

        Result<ulong> next = database.GetNextId(file);
        if (!next.Ok)
            return Result.Failure(next.Error);

        JsonObject meta = new() { ["id"] = next.Value, ["type"] = type };
        foreach ((string key, JsonNode? value) in settings)
            meta[key] = value?.DeepClone();

        Result written = _files.Write(sidecar, meta.ToJsonString(Json.Indented));
        if (!written.Ok)
            return Result.Failure($"{sidecar} was not written: {written.Error}");

        // A gem that watches the folder gives the asset to Reload only after its changes settle, and a run can have
        // no such gem, so the folders are read now: the next file gets the id after this one, and the asset loads at once. No folder joins them during the read,
        // because both happen on the game thread.
        IndexedFile made = new(next.Value, type, database.GetAssetPath(file), file, default);
        Reindex(Database.Directories, ImmutableHashSet.Create(StringComparer.OrdinalIgnoreCase, made.Path));

        return Result.Success(made);
    }

    /// <summary>
    /// Adds <paramref name="folder"/> to the asset directories, with the asset paths in it under
    /// <paramref name="root"/>, and indexes them again.
    /// </summary>
    /// <remarks>
    /// It comes after the directories added before it, which win a path that it shares with them, and before Magic's
    /// built-in one, which all of them win over. A folder that does not exist, or that is added already, is left out.
    /// Game thread.
    /// </remarks>
    internal void AddDirectory(string folder, string root)
    {
        folder = folder.TrimEnd('/', '\\');
        if (!_files.DirectoryExists(folder))
            return;

        if (Database.Directories.Any(added => added.Folder.Equals(folder, StringComparison.OrdinalIgnoreCase)))
            return;

        AssetDirectory directory = new(folder, root);

        // Told to the watches before it is read, so nothing written meanwhile is missed. Only this directory is read:
        // the others are as their listings have them.
        foreach (Action<string> watch in _folderWatches)
        {
            watch(folder);
        }

        long readStart = Metrics.AssetIndexDurations.Start();
        _listings.Read(directory);
        Metrics.AssetIndexDurations.RecordSince(readStart);
        List<(TaskCompletionSource<Made> Waiter, Made Gone)> told = [];
        List<string> unloaded = [];
        while (true)
        {
            AssetDatabase database = Database;
            ImmutableArray<AssetDirectory> directories = database.Directories.IsEmpty
                ? [directory]
                : database.Directories.Insert(database.Directories.Length - 1, directory);
            long indexStart = Metrics.AssetIndexDurations.Start();
            AssetIndex index = AssetIndex.Create(_listings, directories, BuiltIn);
            Metrics.AssetIndexDurations.RecordSince(indexStart);
            lock (_gate)
            {
                // Indexed again meanwhile, they are read again, so neither read loses what the other found.
                if (!ReferenceEquals(Database.Index, database.Index))
                {
                    _listings.Read(directory);
                    continue;
                }

                // A file deleted since the last index has no asset now, as in Reindex.
                Loads = RemoveGone(Loads, database.Index, index, told, unloaded);
                Database = Database with { Directories = directories, Index = index };
            }

            TellUnloaded(told, unloaded);
            Log.Info(
                $"Assets indexed: {folder} as {root}. {index.ById.Count} assets under {directories.Length} folders."
            );

            return;
        }
    }

    /// <summary>
    /// Adds asset type <typeparamref name="T"/>, so a <c>.meta</c> can name it. Core reads and writes its files in
    /// <paramref name="format"/>, or a gem does when it is null.
    /// </summary>
    /// <remarks>
    /// A name that another type has already stays with that type, and is an error. Game thread.
    /// </remarks>
    internal void AddType<T>(AssetFileFormat? format)
        where T : class, IAsset<T>
    {
        AssetType declared = new(typeof(T), format, RunImportAsync<T>, ExportLoadedAsync<T>);
        Type first;
        lock (_gate)
        {
            if (!Types.ByName.ContainsKey(declared.Type.Name))
                Types = Types with { ByName = Types.ByName.Add(declared.Type.Name, declared) };

            first = Types.ByName[declared.Type.Name].Type;
        }

        if (first != declared.Type)
        {
            Log.Error(
                $"{declared.Type.FullName} and {first.FullName} are both asset types named {declared.Type.Name}, so a "
                    + ".meta's \"type\" names the first."
            );
        }
    }

    /// <summary>
    /// Makes a load of an asset type in <paramref name="reads"/> wait until a part of <paramref name="gem"/> registers
    /// to read it, or until the subscription is disposed.
    /// </summary>
    /// <remarks>
    /// <paramref name="reads"/> are the asset types that the gem's registration names an importer for. A gem made earlier
    /// can load such a type. Dispose the subscription when the gem is made and its parts registered, or when it was not
    /// made. Then an asset asked for as a type that only it would read, and that no registered part reads, is read, and
    /// fails as a type that no gem reads. Game thread.
    /// </remarks>
    internal Subscription Expect(string gem, ImmutableArray<Type> reads)
    {
        lock (_gate)
        {
            Types = Types with { Expected = Types.Expected.SetItem(gem, reads) };
        }

        return new Subscription(() =>
        {
            lock (_gate)
            {
                Types = Types with { Expected = Types.Expected.Remove(gem) };
                Loads = StartWanted(Database, Loads);
            }
        });
    }

    /// <summary>
    /// Makes <paramref name="importer"/> read the files of <typeparamref name="T"/>, until the subscription is disposed
    /// when its gem ends.
    /// </summary>
    /// <remarks>
    /// A type that another part reads already stays with that part, and is an error. An asset asked for as the type,
    /// before anything read it, starts now.
    /// </remarks>
    internal Subscription RegisterImporter<T>(IAssetImporter<T> importer)
        where T : IAsset<T> => RegisterPart(importer, [typeof(T)], []);

    /// <summary>
    /// Makes <paramref name="exporter"/> write the files of <typeparamref name="T"/>, until the subscription is disposed
    /// when its gem ends.
    /// </summary>
    internal Subscription RegisterExporter<T>(IAssetExporter<T> exporter)
        where T : IAsset<T> => RegisterPart(exporter, [], [typeof(T)]);

    /// <summary>
    /// Indexes <paramref name="directories"/> again after <paramref name="touched"/> changed, and makes the
    /// changed assets again. Any thread.
    /// </summary>
    /// <remarks>
    /// <paramref name="touched"/> holds asset paths. A held asset is read again when its file
    /// changed, it lists a folder that changed, or it was made from one of those. An asset that nothing holds is
    /// forgotten. Each asset to make again gets <see cref="AssetChanged"/>. It returns false and does nothing when a
    /// directory was added during the read.
    /// </remarks>
    internal bool Reindex(ImmutableArray<AssetDirectory> directories, IReadOnlySet<string> touched)
    {
        long start = Metrics.AssetIndexDurations.Start();
        _listings.Refresh(directories, touched);
        AssetIndex now = AssetIndex.Create(_listings, directories, BuiltIn);
        Metrics.AssetIndexDurations.RecordSince(start);

        List<(TaskCompletionSource<Made> Waiter, Made Gone)> told = [];
        List<string> unloaded = [];
        List<AssetChanged> changes = [];
        int reloading = 0;
        lock (_gate)
        {
            AssetDatabase database = Database;
            if (database.Directories != directories)
                return false;

            AssetIndex before = database.Index;
            AssetLoads loads = RemoveGone(Loads, database.Index, now, told, unloaded);
            HashSet<ulong> changed = AssetIndex.Diff(database.Index, now, touched);
            changed.UnionWith(loads.GetListersOf(touched));
            HashSet<ulong> reload = [.. changed, .. loads.GetMadeFromThese(changed)];
            foreach (ulong id in reload)
            {
                IndexedFile? file = now.ById.GetValueOrDefault(id) ?? before.ById.GetValueOrDefault(id);
                changes.Add(
                    new AssetChanged(id, file is null ? null : Types.ByName.GetValueOrDefault(file.Type)?.Type)
                );
            }

            database = database with { Index = now };
            foreach (ulong id in changed)
            {
                database = database.RemoveDependencies(id);
            }

            foreach (ulong id in reload)
            {
                if (!loads.Entries.TryGetValue(id, out AssetEntry? entry))
                    continue;

                // One not read yet reads the file as it is now; one being read is read again as that lands.
                if (entry.Stage == AssetStage.Wanted)
                    continue;

                // A loaded asset that nothing holds is let go, not read again: the next ask reads the file as it is. A
                // failed one is read again, so its asker hears when it loads.
                if (entry.Stage == AssetStage.Loaded && entry.GetValue() is null && entry.Error.Length == 0)
                {
                    unloaded.Add(database.GetName(id));
                    loads = loads with { Entries = loads.Entries.Remove(id) };

                    continue;
                }

                reloading++;
                loads =
                    entry.Stage == AssetStage.Loaded
                        ? StartRead(database, loads, id, entry)
                        : loads with
                        {
                            Entries = loads.Entries.SetItem(id, entry with { IsStale = true }),
                        };
            }

            Database = database;
            Loads = loads;
        }

        TellUnloaded(told, unloaded);
        foreach (AssetChanged change in changes)
        {
            _events.Publish(change);
        }

        if (reloading > 0)
            Log.Info($"Reloading {reloading} assets.");

        return true;
    }

    /// <summary>
    /// Whether something reads <typeparamref name="T"/>'s files: Core itself, or a gem that is made.
    /// </summary>
    internal bool CanImport<T>()
        where T : IAsset<T> => CanImport(typeof(T), Types);

    /// <summary>
    /// Asset <paramref name="id"/> as <paramref name="type"/>, at once when it has loaded, else once it has been
    /// imported; asked for by asset <paramref name="dependent"/>'s importer when that is not 0.
    /// </summary>
    internal async Task<Made> RequestAsync(
        ulong id,
        ulong dependent,
        Type type,
        AssetImportRun import,
        IProgress<LoadProgress>? progress,
        CancellationToken cancel
    )
    {
        string work = $"Loading {Database.GetName(id)}";
        progress?.Report(new LoadProgress(work, 0, 1));

        Task<Made> answer;
        lock (_gate)
        {
            (Loads, answer) = Request(Database, Loads, id, dependent, type, import, progress);
        }

        Made made = await answer.WaitAsync(cancel).ConfigureAwait(false);
        progress?.Report(new LoadProgress(work, 1, 1));

        return made;
    }

    /// <summary>
    /// Imports asset <paramref name="id"/> as a <typeparamref name="T"/> on a worker, through the cache, and says what
    /// it made.
    /// </summary>
    internal async Task<Made> RunImportAsync<T>(
        ulong id,
        IndexedFile file,
        object? importer,
        IProgress<LoadProgress>? progress,
        CancellationToken cancel
    )
        where T : IAsset<T>
    {
        string notAsset = $"{file.Path} is not a {typeof(T).Name}: ";
        IAssetImporter<T>? reader = importer as IAssetImporter<T>;

        if (
            reader is not null
            && !reader.Extensions.Any(extension => file.Path.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
        )
        {
            string extensions = string.Join(", ", reader.Extensions);

            return Fail($"{notAsset}a {typeof(T).Name}'s file ends in {extensions}.");
        }

        string typeName = typeof(T).Name;
        int importerVersion = reader?.Version ?? 0;

        // The version of a file that did not change is known without reading it.
        long start = Metrics.AssetLoadDurations.Start();
        SourceVersions.Lookup lookup = _versions.Find(file.File, file.Settings, importerVersion);
        RecordPhase(start, typeName, "version_lookup");
        byte[]? bytes = null;
        if (lookup.Version is not { } version)
        {
            Result<byte[]> read = await ReadSourceAsync(file, typeName, cancel).ConfigureAwait(false);
            if (!read.Ok)
                return Fail(read.Error);

            bytes = read.Value;
            start = Metrics.AssetLoadDurations.Start();
            version = AssetIndex.ComputeVersion(bytes, file.Settings, importerVersion);
            _versions.Remember(lookup, version);
            RecordPhase(start, typeName, "hash");
        }

        Result<AssetMetadata> metadata = ReadSettings<T>(file.Settings);
        if (!metadata.Ok)
            return new Made(Result.Failure(notAsset + metadata.Error), version);

        // What was made of the file before, by its id and version, when its importer is also a cache.
        ICache<T>? cache = reader as ICache<T>;
        if (cache is not null)
        {
            start = Metrics.AssetLoadDurations.Start();
            Result<T> cached = await _buildCache.ReadAsync(id, version, cache, cancel).ConfigureAwait(false);
            RecordPhase(start, typeName, "cache_read");
            if (cached.Ok)
            {
                start = Metrics.AssetLoadDurations.Start();
                Made fromCache = await PreprocessAsync(id, version, cached.Value, cancel).ConfigureAwait(false);
                RecordPhase(start, typeName, "preprocess");

                return fromCache;
            }
        }

        if (bytes is null)
        {
            Result<byte[]> read = await ReadSourceAsync(file, typeName, cancel).ConfigureAwait(false);
            if (!read.Ok)
                return Fail(read.Error);

            bytes = read.Value;
        }

        start = Metrics.AssetLoadDurations.Start();
        Result<T> imported = reader is not null
            ? await reader
                .ImportAsync(new AssetFile(id, file.Path, bytes, metadata.Value, version), progress, cancel)
                .ConfigureAwait(false)
            : ReadCoreFormat<T>(Types.FindFormat(typeof(T)), bytes, file.Settings);
        RecordPhase(start, typeName, "import");
        if (!imported.Ok)
            return new Made(Result.Failure(notAsset + imported.Error), version);

        // The waiters are told once it is imported; the entry reaches the disk meanwhile.
        if (cache is not null)
        {
            start = Metrics.AssetLoadDurations.Start();
            KeepWriting(_buildCache.WriteAsync(id, version, imported.Value, cache, CancellationToken.None));
            RecordPhase(start, typeName, "cache_write");
        }

        start = Metrics.AssetLoadDurations.Start();
        Made preprocessed = await PreprocessAsync(id, version, imported.Value, cancel).ConfigureAwait(false);
        RecordPhase(start, typeName, "preprocess");

        return preprocessed;
    }

    /// <summary>
    /// Cancels each load that is still awaited or asked for later.
    /// </summary>
    /// <remarks>
    /// Only the host calls it, at the end of the run, on its thread.
    /// </remarks>
    protected override void OnDispose()
    {
        List<TaskCompletionSource<Made>> waiting;
        lock (_gate)
        {
            waiting = [.. Loads.Entries.Values.SelectMany(entry => entry.Waiting)];
        }

        foreach (TaskCompletionSource<Made> waiter in waiting)
        {
            waiter.TrySetCanceled(_app.Lifetime);
        }

        // A write that the run leaves half done is a temporary file that the next run ignores; a short wait keeps the
        // entries that are nearly written.
        WaitForWrites();
    }

    private static void RecordPhase(long start, string type, string phase) =>
        Metrics.AssetLoadDurations.RecordSince(
            start,
            new KeyValuePair<string, object?>(Metrics.TypeTag, type),
            new KeyValuePair<string, object?>(Metrics.PhaseTag, phase)
        );

    // Reads the .meta settings as the values of the import settings of T. An unknown key or a value of the wrong type
    // fails.
    private static Result<AssetMetadata> ReadSettings<T>(JsonElement settings)
        where T : IAsset<T>
    {
        Dictionary<string, string> byKey = [with(StringComparer.Ordinal)];
        ImmutableDictionary<string, object?>.Builder values = ImmutableDictionary.CreateBuilder<string, object?>(
            StringComparer.Ordinal
        );
        foreach (ImportSetting setting in T.ImportSettings)
        {
            byKey.Add(JsonNamingPolicy.CamelCase.ConvertName(setting.Property), setting.Property);
            values[setting.Property] = setting.Default;
        }

        if (settings.GetPropertyCount() == 0)
            return Result.Success(new AssetMetadata(values.ToImmutable()));

        Result<JsonTypeInfo> contract = Json.FindContract(typeof(T));
        if (!contract.Ok)
            return Result.Failure(contract.Error);

        foreach (JsonProperty setting in settings.EnumerateObject())
        {
            if (!byKey.TryGetValue(setting.Name, out string? property))
            {
                string takes = byKey.Count == 0 ? "none" : string.Join(", ", byKey.Keys);
                return Result.Failure(
                    $"its .meta sets \"{setting.Name}\", which a {typeof(T).Name} does not take; it takes {takes}."
                );
            }

            Type type = contract.Value.Properties.First(member => member.Name == property).PropertyType;
            Result<object> value = Json.Read(setting.Value, type);
            if (!value.Ok)
                return Result.Failure($"its .meta's \"{setting.Name}\" is not a {type.Name}: {value.Error}");

            values[property] = value.Value;
        }

        return Result.Success(new AssetMetadata(values.ToImmutable()));
    }

    // Reads bytes in the AssetFileFormat of T, with the .meta settings set over them.
    private static Result<T> ReadCoreFormat<T>(
        AssetFileFormat? format,
        ReadOnlyMemory<byte> bytes,
        JsonElement settings
    )
        where T : IAsset<T>
    {
        if (format is null)
            return Result.Failure($"no gem the project lists reads {typeof(T).Name}s.");

        if (format == AssetFileFormat.Json && settings.GetPropertyCount() == 0)
            return Json.Read<T>(bytes.Span);

        JsonObject json;
        if (format == AssetFileFormat.Json)
        {
            Result<JsonObject> read = Json.Read<JsonObject>(bytes.Span);
            if (!read.Ok)
                return Result.Failure(read.Error);

            json = read.Value;
        }
        else
        {
            ReadOnlySpan<byte> text = bytes.Span;
            if (text.StartsWith(Encoding.UTF8.Preamble))
                text = text[Encoding.UTF8.Preamble.Length..];

            json = new JsonObject { ["text"] = Encoding.UTF8.GetString(text) };
        }

        foreach (JsonProperty setting in settings.EnumerateObject())
        {
            json[setting.Name] = JsonNode.Parse(setting.Value.GetRawText());
        }

        return Json.Read<T>(Encoding.UTF8.GetBytes(json.ToJsonString(Json.Options)));
    }

    // Writes asset in the AssetFileFormat of T, without the import settings that the .meta holds.
    private static Result<ReadOnlyMemory<byte>> WriteCoreFormat<T>(
        T asset,
        AssetFileFormat format,
        bool includesDefaults
    )
        where T : IAsset<T>
    {
        Result<JsonElement> written = Json.Write(asset, typeof(T), includesDefaults);
        if (!written.Ok)
            return Result.Failure(written.Error);

        if (JsonObject.Create(written.Value) is not { } json)
            return Result.Failure($"a {typeof(T).Name} is not a JSON object.");

        foreach (ImportSetting setting in T.ImportSettings)
        {
            json.Remove(JsonNamingPolicy.CamelCase.ConvertName(setting.Property));
        }

        if (format == AssetFileFormat.Json)
            return Result.Success<ReadOnlyMemory<byte>>(Encoding.UTF8.GetBytes(json.ToJsonString(Json.Indented)));

        return json["text"]?.GetValue<string>() is { } text
            ? Result.Success<ReadOnlyMemory<byte>>(Encoding.UTF8.GetBytes(text))
            : Result.Failure($"a {typeof(T).Name} has no text.");
    }

    // The type of the indexed assets that have the extension of file.
    private static string? GetTypeOf(AssetIndex index, string file) =>
        index
            .ById.Values.FirstOrDefault(asset =>
                string.Equals(
                    Path.GetExtension(asset.Path),
                    Path.GetExtension(file),
                    StringComparison.OrdinalIgnoreCase
                )
            )
            ?.Type;

    // Core reads the types that it has a format for, and a gem reads the types that it imports.
    private static bool CanImport(Type type, AssetTypes types) =>
        types.FindFormat(type) is not null || types.Importers.ContainsKey(type);

    private static Made Fail(string error) => new(Result.Failure(error), 0);

    // Takes out of loads each entry whose file the index had before and has not now, and adds its waiters to told and
    // its path to unloaded. Under _gate.
    private static AssetLoads RemoveGone(
        AssetLoads loads,
        AssetIndex before,
        AssetIndex now,
        List<(TaskCompletionSource<Made> Waiter, Made Gone)> told,
        List<string> unloaded
    )
    {
        foreach ((ulong id, AssetEntry entry) in loads.Entries)
        {
            if (now.ById.ContainsKey(id) || !before.ById.TryGetValue(id, out IndexedFile? file))
                continue;

            Made gone = Fail($"{file.Path} is gone.");
            told.AddRange(entry.Waiting.Select(waiter => (waiter, gone)));
            unloaded.Add(file.Path);
            loads = loads with { Entries = loads.Entries.Remove(id) };
        }

        return loads;
    }

    // Tells each waiter of an asset taken out that it is gone, and logs each asset unloaded. Not under _gate.
    private static void TellUnloaded(List<(TaskCompletionSource<Made> Waiter, Made Gone)> told, List<string> unloaded)
    {
        foreach ((TaskCompletionSource<Made> waiter, Made gone) in told)
        {
            waiter.TrySetResult(gone);
        }

        foreach (string asset in unloaded)
        {
            Log.Verbose($"Asset unloaded: {asset}.");
        }
    }

    // A hash of the path, in any case.
    private static ulong GetRegisteredId(string path) =>
        XxHash64.HashToUInt64(Encoding.UTF8.GetBytes(path.ToUpperInvariant()));

    // A hash of the source's id and the name, as the id of a generated asset.
    private static ulong GetGeneratedId(ulong source, string name) =>
        XxHash64.HashToUInt64([.. BitConverter.GetBytes(source), .. Encoding.UTF8.GetBytes(name)]);

    // The version of a generated asset: its source's version and its generator's, so that a change to either dirties
    // what the generator and each preprocessor cached of it.
    private static ulong GetGeneratedVersion(ulong source, int generator) =>
        XxHash3.HashToUInt64([.. BitConverter.GetBytes(source), .. BitConverter.GetBytes(generator)]);

    // Nothing reads type yet, and a gem that is not made yet will.
    private static bool WaitsForGem(Type type, AssetTypes types) =>
        !CanImport(type, types) && types.Expected.Values.Any(reads => reads.Contains(type));

    // Gives gem each of types that no other gem has.
    private static ImmutableDictionary<Type, object> Claim(
        ImmutableDictionary<Type, object> gems,
        ImmutableArray<Type> types,
        object gem
    )
    {
        foreach (Type type in types)
        {
            if (!gems.ContainsKey(type))
                gems = gems.Add(type, gem);
        }

        return gems;
    }

    // Takes from gem each of types that it has.
    private static ImmutableDictionary<Type, object> Release(
        ImmutableDictionary<Type, object> gems,
        ImmutableArray<Type> types,
        object gem
    )
    {
        foreach (Type type in types)
        {
            if (gems.TryGetValue(type, out object? other) && ReferenceEquals(other, gem))
                gems = gems.Remove(type);
        }

        return gems;
    }

    // Logs each of types that another gem has, so gem does not get it.
    private static void LogClaimedByOthers(
        ImmutableDictionary<Type, object> gems,
        ImmutableArray<Type> types,
        object gem,
        string verb
    )
    {
        foreach (Type type in types)
        {
            object other = gems[type];
            if (!ReferenceEquals(other, gem))
            {
                Log.Error(
                    $"{GemName.Of(gem.GetType())} {verb} {type.Name}s, which {GemName.Of(other.GetType())} {verb} already, so it "
                        + "does not."
                );
            }
        }
    }

    // Gives part the types it reads and writes that no other part has, until the subscription is disposed.
    private Subscription RegisterPart(object part, ImmutableArray<Type> reads, ImmutableArray<Type> writes)
    {
        AssetTypes claimed;
        lock (_gate)
        {
            claimed = Types with
            {
                Importers = Claim(Types.Importers, reads, part),
                Exporters = Claim(Types.Exporters, writes, part),
            };
            Types = claimed;
            Loads = StartWanted(Database, Loads);
        }

        LogClaimedByOthers(claimed.Importers, reads, part, "reads");
        LogClaimedByOthers(claimed.Exporters, writes, part, "writes");

        return new Subscription(() =>
        {
            lock (_gate)
            {
                Types = Types with
                {
                    Importers = Release(Types.Importers, reads, part),
                    Exporters = Release(Types.Exporters, writes, part),
                };
            }
        });
    }

    // The generator of tag when source has the tag and it makes a TMade from a T, else null.
    private IAssetGenerator<T, TMade>? FindGenerator<T, TMade>(IndexedFile source, string tag)
        where T : IAsset<T>
        where TMade : IAsset<TMade> =>
        source.Tags.Contains(tag) ? Types.Generators.GetValueOrDefault(tag) as IAssetGenerator<T, TMade> : null;

    // The version that a load of asset gets, when it is known without a read of its file: the version it loaded at,
    // the record of its file, or for a generated asset the known version of its source; null when none knows it.
    private ulong? FindKnownVersion<T>(AssetHandle<T> asset)
        where T : IAsset<T>
    {
        if (Loads.Entries.TryGetValue(asset.Id, out AssetEntry? entry) && entry.Current is { } kept)
            return kept.Version;

        if (Database.Generated.TryGetValue(asset.Id, out GeneratedAsset? generated))
            return generated.FindKnownVersion();

        return Database.Index.ById.TryGetValue(asset.Id, out IndexedFile? file)
            ? _versions.Find(file.File, file.Settings, GetImporterVersion<T>()).Version
            : null;
    }

    // The version of the importer of T, or 0 when Core reads it.
    private int GetImporterVersion<T>()
        where T : IAsset<T> =>
        Types.Importers.GetValueOrDefault(typeof(T)) is IAssetImporter<T> reader ? reader.Version : 0;

    private Result<AssetType> FindType(ulong id)
    {
        if (Database.FindFile(id) is not { } indexed)
            return Result.Failure($"no asset has the id {id}.");

        if (!Types.ByName.TryGetValue(indexed.Type, out AssetType? type))
        {
            return Result.Failure(
                $"{indexed.Path} is a {indexed.Type}, which neither Magic nor a gem the project lists holds."
            );
        }

        return Result.Success(type);
    }

    private async Task<Result> ExportLoadedAsync<T>(
        ulong id,
        string file,
        bool includesDefaults,
        IProgress<LoadProgress>? progress,
        CancellationToken cancel
    )
        where T : IAsset<T>
    {
        Result<T> loaded = await LoadAsync(new AssetHandle<T>(id), progress, cancel).ConfigureAwait(false);

        return loaded.Ok
            ? await ExportAsync(loaded.Value, file, includesDefaults, progress, cancel).ConfigureAwait(false)
            : Result.Failure(loaded.Error);
    }

    // Keeps a cache write until it ends, so that Dispose can wait for it.
    private void KeepWriting(Task write)
    {
        _ = _writes.TryAdd(write, 0);
        FinishAsync(write).FireAndForget();

        async Task FinishAsync(Task task)
        {
            try
            {
                await task.ConfigureAwait(false);
            }
            finally
            {
                _ = _writes.TryRemove(task, out _);
            }
        }
    }

    [SuppressMessage(
        "Usage",
        "VSTHRD002:Avoid problematic synchronous waits",
        Justification = "The host ends the run on its own thread, with no context to deadlock, and waits at most 5 s."
    )]
    private void WaitForWrites() =>
        _ = Task.WhenAll(_writes.Keys)
            .ContinueWith(static _ => { }, TaskScheduler.Default)
            .Wait(TimeSpan.FromSeconds(5));

    // Generated asset id from the cache, else made from source with the generator of tag and cached, once each
    // preprocessor of its type has run on it.
    private async Task<Made> GenerateAsync<T, TMade>(
        ulong id,
        AssetHandle<T> source,
        string tag,
        string name,
        CancellationToken cancel
    )
        where T : IAsset<T>
        where TMade : IAsset<TMade>
    {
        string path = Database.GetName(id);
        if (Database.FindFile(source.Id) is not { } file || FindGenerator<T, TMade>(file, tag) is not { } generator)
            return Fail($"{path} is not made: no generator of the tag {tag} makes a {typeof(TMade).Name} from it.");

        // It is made from its source, so a change to the source makes it again, also when it is read from the cache.
        lock (_gate)
        {
            Loads = Loads.AddMadeFrom(id, source.Id);
        }

        // The cache holds it while the source is as it was, which its version tells without a read of the source.
        if (FindKnownVersion(source) is { } known)
        {
            ulong cachedAt = GetGeneratedVersion(known, generator.Version);
            Result<TMade> cached = await _buildCache.ReadAsync(id, cachedAt, generator, cancel).ConfigureAwait(false);
            if (cached.Ok)
                return await PreprocessAsync(id, cachedAt, cached.Value, cancel).ConfigureAwait(false);
        }

        Result<T> loaded = await LoadAsync(source, id, null, cancel).ConfigureAwait(false);
        if (!loaded.Ok)
            return Fail($"{path} is not made: {loaded.Error}");

        // Another load of the asset may have cached it while the source loaded.
        ulong version = GetGeneratedVersion(GetVersion(source), generator.Version);
        Result<TMade> written = await _buildCache.ReadAsync(id, version, generator, cancel).ConfigureAwait(false);
        if (written.Ok)
            return await PreprocessAsync(id, version, written.Value, cancel).ConfigureAwait(false);

        long start = Metrics.AssetLoadDurations.Start();
        Result<TMade> made = generator.Generate(loaded.Value, name);
        RecordPhase(start, typeof(TMade).Name, "generate");
        if (!made.Ok)
            return new Made(Result.Failure($"{path} is not made: {made.Error}"), version);

        KeepWriting(_buildCache.WriteAsync(id, version, made.Value, generator, CancellationToken.None));

        return await PreprocessAsync(id, version, made.Value, cancel).ConfigureAwait(false);
    }

    // The bytes of the file of an asset that loads as a type, or why they could not be read.
    private async Task<Result<byte[]>> ReadSourceAsync(IndexedFile file, string type, CancellationToken cancel)
    {
        long start = Metrics.AssetLoadDurations.Start();
        Result<byte[]> read = await _files.ReadBytesAsync(file.File, cancel).ConfigureAwait(false);
        if (!read.Ok)
            return Result.Failure($"{file.Path} could not be read: {read.Error}");

        RecordPhase(start, type, "read");

        return read;
    }

    // The asset and its handles, once each preprocessor of its type has run on it.
    private async Task<Made> PreprocessAsync<T>(ulong id, ulong version, T asset, CancellationToken cancel)
        where T : IAsset<T>
    {
        // They only read the asset, so they run together.
        ImmutableArray<AssetPreprocessRun> runs = Types.Preprocessors.GetValueOrDefault(typeof(T), []);
        await Task.WhenAll(runs.Select(run => Task.Run(() => run(id, version, asset, cancel), cancel)))
            .ConfigureAwait(false);

        HashSet<ulong> handles = [];
        asset.AddHandles(handles);

        return new Made(Result.Success<object>(asset), version, [.. handles]);
    }

    // Loads each of files whose type Magic or a gem reads.
    private async Task<Result<ImmutableArray<ulong>>> BakeAsync(
        IEnumerable<IndexedFile> files,
        IProgress<LoadProgress>? progress,
        CancellationToken cancel
    )
    {
        AssetTypes types = Types;
        ImmutableArray<ulong> readable =
        [
            .. files
                .Where(file => types.ByName.TryGetValue(file.Type, out AssetType? type) && CanImport(type.Type, types))
                .Select(file => file.Id),
        ];

        Result<object>[] made = await Task.WhenAll(readable.Select(id => LoadAsync(id, progress, cancel)))
            .ConfigureAwait(false);
        string[] errors = [.. made.Where(one => !one.Ok).Select(one => one.Error)];

        return errors.Length == 0 ? Result.Success(readable) : Result.Failure(string.Join(" ", errors));
    }

    // What a request for asset id as type gets, and loads with the request recorded. Under _gate.
    private (AssetLoads, Task<Made>) Request(
        AssetDatabase database,
        AssetLoads loads,
        ulong id,
        ulong dependent,
        Type type,
        AssetImportRun import,
        IProgress<LoadProgress>? progress
    )
    {
        if (_app.Lifetime.IsCancellationRequested)
            return (loads, Task.FromCanceled<Made>(_app.Lifetime));

        if (dependent != 0)
        {
            if (id == dependent || loads.IsMadeFrom(id, dependent))
            {
                string name = database.GetName(dependent);

                return (
                    loads,
                    Task.FromResult(Fail($"{name} depends on itself: something it loads as it is made loads it."))
                );
            }

            // Recorded as what the dependent is made from, so it is made again when this is.
            loads = loads.AddMadeFrom(dependent, id);
        }

        // Kept as a failed entry, so Reindex reads it, and its asker hears, once a file with the id is added.
        if (database.FindFile(id) is not { } file)
        {
            Made none = Fail($"No asset has the id {id}.");
            AssetEntry failed = new()
            {
                Type = type,
                Import = import,
                Stage = AssetStage.Loaded,
                Error = none.Value.Error,
            };

            return (loads with { Entries = loads.Entries.SetItem(id, failed) }, Task.FromResult(none));
        }

        if (file.Type != type.Name)
            return (loads, Task.FromResult(Fail($"{file.Path} is a {file.Type}, so it is not a {type.Name}.")));

        loads.Entries.TryGetValue(id, out AssetEntry? entry);
        if (entry is not null && entry.Type != type)
            return (
                loads,
                Task.FromResult(Fail($"{file.Path} is loaded as a {entry.Type.Name}, so it is not a {type.Name}."))
            );

        if (entry is { Stage: AssetStage.Loaded })
        {
            if (entry.GetOutcome() is { } outcome)
                return (loads, Task.FromResult(outcome));

            // What it made was let go: it is read again, as one never asked for is.
            entry = null;
        }

        TaskCompletionSource<Made> waiter = new(TaskCreationOptions.RunContinuationsAsynchronously);
        if (entry is not null)
        {
            entry = entry with { Waiting = entry.Waiting.Add(waiter) };

            return (loads with { Entries = loads.Entries.SetItem(id, entry) }, waiter.Task);
        }

        // A generated asset is made by its generator.
        entry = new AssetEntry
        {
            Type = type,
            Import = database.Generated.TryGetValue(id, out GeneratedAsset? generated) ? generated.Make : import,
            Stage = AssetStage.Wanted,
            Progress = progress,
            Waiting = [waiter],
        };
        loads = loads with { Entries = loads.Entries.SetItem(id, entry) };

        return (WaitsForGem(type, Types) ? loads : StartRead(database, loads, id, entry), waiter.Task);
    }

    // Starts the read of each wanted asset that no longer waits for a gem. Under _gate.
    private AssetLoads StartWanted(AssetDatabase database, AssetLoads loads)
    {
        foreach ((ulong id, AssetEntry entry) in loads.Entries)
        {
            if (entry.Stage == AssetStage.Wanted && !WaitsForGem(entry.Type, Types))
                loads = StartRead(database, loads, id, entry);
        }

        return loads;
    }

    // Starts the read of asset id on a worker. It forgets what the asset was made from, because the read records
    // that again. Under _gate.
    private AssetLoads StartRead(AssetDatabase database, AssetLoads loads, ulong id, AssetEntry entry)
    {
        IndexedFile file =
            database.FindFile(id) ?? throw new InvalidOperationException($"No asset has the id {id} to read.");
        object? importer = Types.Importers.GetValueOrDefault(entry.Type);
        CancellationToken stopped = _app.Lifetime;
        Task.Run(() => ReadFileAsync(id, entry, file, importer, stopped), stopped).FireAndForget();

        return loads with
        {
            Entries = loads.Entries.SetItem(
                id,
                entry with
                {
                    Stage = AssetStage.Loading,
                    IsStale = false,
                    MadeFrom = [],
                    Folders = [],
                    Progress = null,
                }
            ),
        };
    }

    // Reads file and makes its asset on a worker, then lands what it made.
    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "An importer that throws on a file fails that file, as content that does not load; the run goes on."
    )]
    private async Task ReadFileAsync(
        ulong id,
        AssetEntry entry,
        IndexedFile file,
        object? importer,
        CancellationToken stopped
    )
    {
        Log.Verbose($"Asset loading: {file.Path}.");
        long started = Stopwatch.GetTimestamp();
        Made made;
        try
        {
            made = await entry.Import(id, file, importer, entry.Progress, stopped).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // A cancel as the run ends lands too, and is dropped there with the run's lifetime ended.
            made = Fail($"{file.Path} is not a {entry.Type.Name}: its importer threw: {ex}");
        }

        if (made.Value.Ok)
        {
            Log.Verbose(
                $"Asset loaded: {file.Path}, a {entry.Type.Name}, in {Stopwatch.GetElapsedTime(started).TotalMilliseconds:F0} ms."
            );
        }

        Land(id, made);
    }

    // Takes in what the read of asset id made, tells its waiters, and publishes AssetReloaded for a reload. A failed
    // reload keeps what loaded before, and a read whose file changed meanwhile starts again.
    private void Land(ulong id, Made made)
    {
        AssetEntry? entry;
        AssetEntry done;
        object? before;
        lock (_gate)
        {
            if (!Loads.Entries.TryGetValue(id, out entry) || _app.Lifetime.IsCancellationRequested)
                return;

            if (entry.IsStale)
            {
                Loads = StartRead(Database, Loads, id, entry);

                return;
            }

            before = entry.GetValue();
            if (made.Value.Ok)
            {
                KeptAsset kept = new(new WeakReference<object>(made.Value.Value), made.Version);
                done = entry with { Current = kept, Error = string.Empty };
            }
            else if (before is not null)
                done = entry;
            else
                done = entry with { Current = null, Error = made.Value.Error };

            done = done with { Stage = AssetStage.Loaded, Waiting = [] };
            AssetLoads loads = Loads with { Entries = Loads.Entries.SetItem(id, done) };
            if (made.Value.Ok)
                Database = Database.SetDependencies(id, [.. made.Handles.Union(entry.MadeFrom)]);

            Loads = loads;
        }

        if (!made.Value.Ok && before is not null)
            Log.Error($"{made.Value.Error} What loaded before stays in use.");

        // The waiters get what was made, held here, as the entry holds it only weakly; or what loaded before, a failed
        // reload's.
        Made outcome = made.Value.Ok ? made : done.GetOutcome() ?? made;
        foreach (TaskCompletionSource<Made> waiter in entry.Waiting)
        {
            waiter.TrySetResult(outcome);
        }

        if ((before is not null || entry.Error.Length > 0) && made.Value is { Ok: true, Value: { } asset })
            _events.Publish(new AssetReloaded(id, asset));
    }
}
