using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.IO.Hashing;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Magic.Debugging;
using Magic.Events;
using Magic.Files;
using Magic.Gem;
using Magic.Media.Pipeline;
using Magic.Threading;
using Magic.Utils;

namespace Magic.Media;

/// <summary>
/// Finds, loads and reloads the assets that the files under the asset directories describe.
/// </summary>
/// <remarks>
/// <para>
/// Use it from any thread.
/// </para>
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
/// again. When a file changes, each held asset made from it is made again, and each one gets an
/// <see cref="AssetChanged"/>. An asset that fails to load again keeps what loaded before.
/// </para>
/// <para>
/// A gem's <see cref="IAssetGenerator{T, TMade}"/> makes assets from each asset whose <c>.meta</c> has its tag, such as
/// <c>"tags": ["terrain"]</c>, or from each asset of its type when it has no tag. Such a generated asset is named by
/// its source, the tag and a name (<see cref="GetGenerated{T, TMade}(AssetHandle{T}, string, string)"/>), is kept in
/// <see cref="AssetCache"/>, and loads, reloads and is let go as any other. It has its source's tags, so it can be the
/// source of another generated asset.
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
    private const string BuiltInRoot = "Magic";

    // The .meta settings of a file that has none.
    private static readonly JsonElement _noSettings = JsonElement.Parse("{}");

    // Held only to swap Index, Loads and Parts: never across a wait, a file read or an importer.
    private readonly Lock _gate = new();

    // Each asset type that Core and the gems declare, by the name that a .meta gives it.
    private readonly Named<AssetType> _declared = new("asset type");

    private readonly IFileSystem _files;

    private readonly Folders _folders;

    private readonly JsonDialect _json;

    private readonly Log _log;

    // The same records that _json adds to.
    private readonly HandleRecords _handles;

    private readonly AssetCache _assetCache;

    // Held for a whole read of the asset directories and the swap of Index that follows, so that two reads do not
    // lose what the other found. Take it before _gate.
    private readonly Lock _indexing = new();

    private readonly SourceVersions _versions;

    // The cache writes in progress, which Dispose waits for.
    private readonly ConcurrentDictionary<Task, byte> _writes = new();

    private readonly EventCoordinator _events;

    private readonly Metrics _metrics;

    // Its Lifetime cancels the loads in progress.
    private readonly AppProcess _process;

    private readonly TimeProvider _time;

    /// <summary>
    /// Makes the assets with Magic's built-in folder and the asset types that Core registers; add the rest with
    /// <see cref="AddDirectory"/> and <see cref="RegisterTypes"/>.
    /// </summary>
    /// <remarks>
    /// Core's importers come as Core's parts, as a gem's do.
    /// </remarks>
    internal Assets(
        IFileSystem files,
        Folders folders,
        JsonDialect json,
        HandleRecords handles,
        AssetCache assetCache,
        EventCoordinator events,
        Metrics metrics,
        AppProcess process,
        TimeProvider time,
        Log log
    )
    {
        _files = files;
        _folders = folders;
        _json = json;
        _handles = handles;
        _assetCache = assetCache;
        _events = events;
        _metrics = metrics;
        _process = process;
        _time = time;
        _log = log;
        _versions = Track(new SourceVersions(files, assetCache, time, log));
        AddDirectory(folders.Resources, BuiltInRoot);
        Track(RegisterTypes(Registration.Core.Name, Registration.Core.Given.AssetTypes));
    }

    /// <summary>
    /// Each file that is an asset now, in no order.
    /// </summary>
    /// <remarks>
    /// Any thread can read it.
    /// </remarks>
    public IEnumerable<IndexedFile> Files => Index.ByPath.Values;

    /// <summary>
    /// The folder of each asset directory.
    /// </summary>
    /// <remarks>
    /// Any thread can read it. Core watches no folder: a development gem watches these, and gives what changes to
    /// <see cref="Reload"/>. Each asset directory is added before the gems are made.
    /// </remarks>
    public IEnumerable<string> DirectoryFolders => Index.Directories.Select(static directory => directory.Folder);

    /// <summary>
    /// Whether an asset was asked for and has not landed yet.
    /// </summary>
    /// <remarks>
    /// Any thread can read it.
    /// </remarks>
    internal bool HasLoadsInFlight => Loads.Entries.Values.Any(entry => entry.Stage != AssetStage.Loaded);

    // What was asked for and made now. Any thread reads it, and only a holder of _gate writes it.
    private AssetLoads Loads
    {
        get => Volatile.Read(ref field);
        set => Volatile.Write(ref field, value);
    } = AssetLoads.Empty;

    // The parts that read, write and generate assets now. Any thread reads it, and only a holder of
    // _gate writes it.
    private AssetParts Parts
    {
        get => Volatile.Read(ref field);
        set => Volatile.Write(ref field, value);
    } = AssetParts.Empty;

    // What assets there are now. Any thread reads it, and only a holder of _gate writes it.
    private AssetIndex Index
    {
        get => Volatile.Read(ref field);
        set => Volatile.Write(ref field, value);
    } = AssetIndex.Empty;

    /// <summary>
    /// The <typeparamref name="T"/> at <paramref name="path"/>, or none when no asset there is one.
    /// </summary>
    public AssetHandle<T> Find<T>(string path)
        where T : IAsset<T>
    {
        // An import that finds an asset depends on it.
        if (Index.ByPath.TryGetValue(path, out IndexedFile? found) && found.Type == typeof(T).Name)
        {
            _handles.Add(found.Id);

            return new AssetHandle<T>(found.Id);
        }

        return AssetHandle<T>.None;
    }

    /// <summary>
    /// The default asset of type <typeparamref name="T"/>, from Magic's built-in <c>Resources/</c>, when that type has
    /// one.
    /// </summary>
    /// <remarks>
    /// It is the asset named Default, of any extension, in the folder named for the type:
    /// <c>Magic/Materials/Default.mat</c>, or <c>Magic/Domains/Default/Default.domain</c> for an asset that is a
    /// folder. When the default is missing, it returns none and logs an error on each call.
    /// </remarks>
    public AssetHandle<T> GetDefault<T>()
        where T : IAsset<T>
    {
        Result<IndexedFile> found = FindDefaultOfType(Index, typeof(T).Name, _folders.Resources);
        if (found.Ok)
            return new AssetHandle<T>(found.Value.Id);

        _log.Error($"The default {typeof(T).Name} was not found: {found.Error}");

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

        return Index.ByFolder.TryGetValue(folder, out ImmutableArray<string> paths) ? paths : [];
    }

    /// <summary>
    /// Where <paramref name="asset"/> is, as <see cref="Find{T}"/> takes it; null when no file has its id.
    /// </summary>
    public string? GetPath<T>(AssetHandle<T> asset)
        where T : IAsset<T> => GetPath(asset.Id);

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
            return Result.Failure($"no {typeof(T).Name} was asked for: the handle is none.");

        Made made = await RequestAsync(asset.Id, dependent, typeof(T), RunImportAsync<T>, progress, cancel)
            .ConfigureAwait(false);

        return made.Value.Ok ? Result.Success((T)made.Value.Value) : Result.Failure(made.Value.Error);
    }

    /// <summary>
    /// The one asset that the generator with no tag makes from <paramref name="source"/>, such as the levels of detail
    /// of a model; none when no such generator makes a <typeparamref name="TMade"/> from a <typeparamref name="T"/>.
    /// </summary>
    /// <remarks>
    /// Call it from any thread.
    /// </remarks>
    public AssetHandle<TMade> GetGenerated<T, TMade>(AssetHandle<T> source)
        where T : IAsset<T>
        where TMade : IAsset<TMade> => GetGenerated<T, TMade>(source, string.Empty, typeof(TMade).Name);

    /// <summary>
    /// The asset named <paramref name="name"/> that the generator of <paramref name="tag"/> makes from
    /// <paramref name="source"/>; none when <paramref name="source"/>'s <c>.meta</c> does not have the tag, or no
    /// generator of the tag makes a <typeparamref name="TMade"/> from a <typeparamref name="T"/>.
    /// </summary>
    /// <remarks>
    /// Call it from any thread. It loads as any asset does, from <see cref="AssetCache"/> while its source and its
    /// generator are as they were when it was cached, and else made again. Its id comes from the source's id, the tag
    /// and the name, so it is the same in each run. A load of its id fails until something names it here, so a gem
    /// names each one that a save can hold as the save's domain is read
    /// (<see cref="Worlds.IHookIntoDomainLoading.OnDomainReadAsync"/>). Its path is the source's path, then <c>/</c>,
    /// the tag when there is one, <c>/</c> and the name. The source can be a generated asset too, which has the tags of
    /// its own source.
    /// </remarks>
    public AssetHandle<TMade> GetGenerated<T, TMade>(AssetHandle<T> source, string tag, string name)
        where T : IAsset<T>
        where TMade : IAsset<TMade>
    {
        ArgumentNullException.ThrowIfNull(tag);
        ArgumentNullException.ThrowIfNull(name);

        if (Index.FindFile(source.Id) is not { } file || file.Type != typeof(T).Name)
            return AssetHandle<TMade>.None;

        if (FindGenerator<T, TMade>(file, tag) is null)
            return AssetHandle<TMade>.None;

        string named = GetGeneratedName(tag, name);
        ulong id = GetGeneratedId(source.Id, named);
        lock (_gate)
        {
            if (!Index.Generated.ContainsKey(id))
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
                        && Index.FindFile(source.Id) is { } found
                        && FindGenerator<T, TMade>(found, tag) is { } generator
                            ? GetGeneratedVersion(known, generator.Version)
                            : null
                );
                Index = Index with { Generated = Index.Generated.Add(id, generated) };
            }
        }

        return new AssetHandle<TMade>(id);
    }

    /// <summary>
    /// Writes <paramref name="asset"/> to <paramref name="file"/>, a path on the machine, with no sidecar, or tells why
    /// it could not.
    /// </summary>
    /// <remarks>
    /// With no sidecar, the file is not an asset. The <see cref="IAssetExporter{T}"/> of the type whose extensions the
    /// path ends in writes it. A value that holds the default of its type is left out, unless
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

        AssetParts parts = Parts;
        if (parts.FindExporter(typeof(T), file) is not IAssetExporter<T> exporter)
            return Result.Failure(parts.DescribeMissingPart(typeof(T), file, isExporter: true));

        Result<ReadOnlyMemory<byte>> bytes = await exporter
            .ExportAsync(asset, includesDefaults, progress, cancel)
            .ConfigureAwait(false);
        if (!bytes.Ok)
            return Result.Failure(bytes.Error);

        return await _files.WriteBytesAsync(file, bytes.Value, cancel).ConfigureAwait(false);
    }

    /// <summary>
    /// Loads every asset of a type that Magic or a gem reads, so the cache holds what each caching importer and each
    /// <see cref="IAssetGenerator{T, TMade}"/> with no tag makes.
    /// </summary>
    /// <remarks>
    /// It gives their ids, or why one could not be loaded.
    /// </remarks>
    public Task<Result<ImmutableArray<ulong>>> BakeAsync(IProgress<LoadProgress>? progress, CancellationToken cancel) =>
        BakeAsync(Index.ById.Values, progress, cancel);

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

        AssetIndex index = Index;
        if (index.ByPath.TryGetValue(path, out IndexedFile? file))
            return BakeAsync([file], progress, cancel);

        // The files in the folder and in every folder under it.
        string folder = path.TrimEnd('/');
        List<IndexedFile> under = [];
        foreach ((string indexed, ImmutableArray<string> files) in index.ByFolder)
        {
            bool isUnder =
                indexed.Equals(folder, StringComparison.OrdinalIgnoreCase)
                || indexed.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase);
            if (isUnder)
                under.AddRange(files.Select(held => index.ByPath[held]));
        }

        if (under.Count == 0)
        {
            return Task.FromResult<Result<ImmutableArray<ulong>>>(
                Result.Failure($"no asset is at {path}, and no folder of assets.")
            );
        }

        return BakeAsync(under, progress, cancel);
    }

    /// <summary>
    /// Reads again what changed on disk at <paramref name="files"/>, the full paths of files or folders under the asset
    /// directories, and makes again each held asset that was made from one of them.
    /// </summary>
    /// <remarks>
    /// Call it from any thread. A change to a sidecar counts as a change to its file, and a path under no asset
    /// directory is left out. Give all the paths that changed together in one call, as each call indexes the
    /// directories again.
    /// </remarks>
    public void Reload(IReadOnlyCollection<string> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        AssetIndex index = Index;
        HashSet<string> touched = [with(StringComparer.OrdinalIgnoreCase)];
        foreach (string file in files)
        {
            if (index.FindDirectory(file)?.GetPath(file) is not { } path)
                continue;

            touched.Add(
                path.EndsWith(IndexedFile.Sidecar, StringComparison.OrdinalIgnoreCase)
                    ? path[..^IndexedFile.Sidecar.Length]
                    : path
            );
        }

        if (touched.Count > 0)
            Reindex(touched);
    }

    /// <summary>
    /// The file of the asset at the asset path <paramref name="path"/>; null when no asset is there.
    /// </summary>
    /// <remarks>
    /// Call it from any thread.
    /// </remarks>
    public IndexedFile? FindFile(string path) => Index.ByPath.GetValueOrDefault(path);

    /// <summary>
    /// The file of asset <paramref name="id"/>; null when no file has the id, as for a generated asset.
    /// </summary>
    /// <remarks>
    /// Call it from any thread.
    /// </remarks>
    public IndexedFile? FindFile(ulong id) => Index.ById.GetValueOrDefault(id);

    /// <summary>
    /// Each asset that asset <paramref name="id"/> depends on, also through another asset: what it is made from, and
    /// what it holds a handle to.
    /// </summary>
    /// <remarks>
    /// Call it from any thread. It tells what is known from the loads so far: an asset that was not loaded yet depends
    /// on nothing here.
    /// </remarks>
    public IReadOnlySet<ulong> GetDependencies(ulong id) => Loads.GetDependencies(id);

    /// <summary>
    /// Loads asset <paramref name="id"/> as the type its <c>.meta</c> names, and writes it to <paramref name="file"/>
    /// as <see cref="ExportAsync{T}"/> does.
    /// </summary>
    public async Task<Result> ExportAsync(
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
    /// Loads asset <paramref name="id"/> as the type its <c>.meta</c> names, or tells why it could not.
    /// </summary>
    /// <remarks>
    /// Each caller gets the same object.
    /// </remarks>
    public async Task<Result<object>> LoadAsync(ulong id, IProgress<LoadProgress>? progress, CancellationToken cancel)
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
    /// </summary>
    /// <remarks>
    /// Call it on the game thread.
    /// </remarks>
    public Result<IndexedFile> FindDefault(string file)
    {
        AssetIndex index = Index;
        if (FindTypeByExtension(index, file) is not { } type)
        {
            return Result.Failure(
                $"no asset of this run has the extension of {file}, so the type of a new asset in it is not known."
            );
        }

        return FindDefaultOfType(index, type, _folders.Resources);
    }

    /// <summary>
    /// Writes a <c>.meta</c> for <paramref name="file"/>, and indexes the asset directories again.
    /// </summary>
    /// <remarks>
    /// Call it on the game thread. The <c>.meta</c> gets the next free id of the asset directory, the type of the other
    /// files with the same extension, and <paramref name="settings"/>. A file that has a <c>.meta</c> keeps it, and then
    /// settings are an error.
    /// </remarks>
    public Result<IndexedFile> CreateSidecar(string file, JsonObject settings)
    {
        if (!_files.FileExists(file))
            return Result.Failure($"there is no file at {file}.");

        AssetIndex index = Index;
        string sidecar = file + IndexedFile.Sidecar;
        if (_files.FileExists(sidecar))
        {
            if (settings.Count != 0)
            {
                return Result.Failure(
                    $"{sidecar} holds the import settings of {file} already, and this would write them "
                        + "again; set them in that .meta."
                );
            }

            Result<IndexedFile> held = AssetIndex.ReadSidecar(_files, _json, sidecar, index.GetAssetPath(file), file);

            return held.Ok ? held : Result.Failure($"{sidecar} is not a sidecar, so {file} is no asset: {held.Error}");
        }

        if (FindTypeByExtension(index, file) is not { } type)
        {
            return Result.Failure(
                $"no asset of this run has the extension of {file}, so its type is not known; give the file an "
                    + ".meta with the type itself."
            );
        }

        Result<ulong> next = index.FindNextId(file);
        if (!next.Ok)
            return Result.Failure(next.Error);

        JsonObject meta = new() { ["id"] = next.Value, ["type"] = type };
        foreach ((string key, JsonNode? value) in settings)
        {
            meta[key] = value?.DeepClone();
        }

        Result written = _files.WriteText(sidecar, meta.ToJsonString(_json.Indented));
        if (!written.Ok)
            return Result.Failure($"{sidecar} was not written: {written.Error}");

        // A gem that watches the folder gives the asset to Reload only after its changes settle, and a run can have
        // no such gem, so the folders are read now: the next file gets the id after this one, and the asset loads at
        // once.
        IndexedFile made = new(next.Value, type, index.GetAssetPath(file), file, default);
        Reindex(ImmutableHashSet.Create(StringComparer.OrdinalIgnoreCase, made.Path));

        return Result.Success(made);
    }

    /// <summary>
    /// Where the asset with <paramref name="id"/> is, for code that has only the id; null when no file has it.
    /// </summary>
    internal string? GetPath(ulong id) => Index.FindFile(id)?.Path;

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

        if (Index.Directories.Any(added => added.Folder.Equals(folder, StringComparison.OrdinalIgnoreCase)))
            return;

        // Only this directory is read: the others are as they were last read.
        AssetDirectory directory = new AssetDirectory(folder, root).Read(_files, _json, _log);
        AssetIndex index;
        lock (_indexing)
        {
            long start = _metrics.AssetIndexDurations.Start(_time);
            AssetIndex before = Index;
            ImmutableArray<AssetDirectory> directories = before.Directories.IsEmpty
                ? [directory]
                : before.Directories.Insert(before.Directories.Length - 1, directory);
            index = AssetIndex.Create(directories, _folders.Resources, _log);
            _metrics.AssetIndexDurations.RecordSince(start, _time);
            lock (_gate)
            {
                Index = KeepGenerated(index);
            }
        }

        _log.Info(
            $"Indexed {folder} as {root}: the run has {index.ById.Count} assets in {index.Directories.Length} asset directories."
        );
    }

    /// <summary>
    /// Adds the asset types that <paramref name="gem"/> declares, so a <c>.meta</c> can name each, until the
    /// subscription is disposed when the gem ends.
    /// </summary>
    /// <remarks>
    /// Call it on the game thread.
    /// </remarks>
    internal Subscription RegisterTypes(string gem, IEnumerable<Func<Assets, AssetType>> types) =>
        _declared.Register(gem, types.Select(create => create(this)).Select(type => (type.Type.Name, type)));

    /// <summary>
    /// Asset type <typeparamref name="T"/>, with how these assets read and write its files.
    /// </summary>
    internal AssetType CreateType<T>()
        where T : class, IAsset<T> => new(typeof(T), RunImportAsync<T>, ExportLoadedAsync<T>);

    /// <summary>
    /// Makes a load of an asset type that no part reads yet wait until the subscription is disposed, as a part that is
    /// not made yet may read it.
    /// </summary>
    /// <remarks>
    /// Dispose the subscription when every gem is made. Then an asset asked for as a type that no part reads is read,
    /// and fails as a type that no gem reads. Game thread.
    /// </remarks>
    internal Subscription ExpectImporters()
    {
        lock (_gate)
        {
            Parts = Parts with { IsWaitingForGems = true };
        }

        return new Subscription(() =>
        {
            lock (_gate)
            {
                Parts = Parts with { IsWaitingForGems = false };
                Loads = StartWanted(Index, Loads);
            }
        });
    }

    /// <summary>
    /// Has <paramref name="generator"/> make the generated assets of the assets of its type, until the subscription is
    /// disposed when its gem ends.
    /// </summary>
    /// <remarks>
    /// When another generator makes the same type from the same type for the same tag already, the assets stay with
    /// that one, and it is an error.
    /// </remarks>
    internal Subscription RegisterGenerator<T, TMade>(IAssetGenerator<T, TMade> generator)
        where T : IAsset<T>
        where TMade : IAsset<TMade>
    {
        AssetGenerator added = new(
            generator.Tag,
            typeof(T),
            typeof(TMade),
            generator,
            (id, version, asset, cancel) => GenerateOnImportAsync(generator, id, version, (T)asset, cancel)
        );
        AssetGenerator? other;
        lock (_gate)
        {
            other = Parts.Generators.FirstOrDefault(added.HasClashWith);
            if (other is null)
                Parts = Parts with { Generators = Parts.Generators.Add(added) };
        }

        if (other is not null)
        {
            _log.Error(
                $"{GemName.Get(generator.GetType())} makes {typeof(TMade).Name}s from the {typeof(T).Name}s tagged "
                    + $"\"{generator.Tag}\", which {GemName.Get(other.Generator.GetType())} makes already, so it does not."
            );

            return new Subscription(static () => { });
        }

        return new Subscription(() =>
        {
            lock (_gate)
            {
                Parts = Parts with { Generators = Parts.Generators.Remove(added) };
            }
        });
    }

    /// <summary>
    /// Makes <paramref name="importer"/> read the files of <typeparamref name="T"/> that end in its extensions, until
    /// the subscription is disposed when its gem ends.
    /// </summary>
    /// <remarks>
    /// When another part reads one of its extensions already, the files stay with that part, and it is an error. An
    /// asset asked for as the type, before anything read its file, starts now.
    /// </remarks>
    internal Subscription RegisterImporter<T>(IAssetImporter<T> importer)
        where T : IAsset<T> =>
        RegisterPart(new AssetFilePart(typeof(T), importer.Extensions, importer, IsExporter: false));

    /// <summary>
    /// Makes <paramref name="exporter"/> write the files of <typeparamref name="T"/> that end in its extensions, until
    /// the subscription is disposed when its gem ends.
    /// </summary>
    internal Subscription RegisterExporter<T>(IAssetExporter<T> exporter)
        where T : IAsset<T> =>
        RegisterPart(new AssetFilePart(typeof(T), exporter.Extensions, exporter, IsExporter: true));

    /// <summary>
    /// Whether a part that is made reads <typeparamref name="T"/>'s files.
    /// </summary>
    internal bool CanImport<T>()
        where T : IAsset<T> => Parts.FileParts.Any(static part => part.Type == typeof(T) && !part.IsExporter);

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
            waiting = [.. Loads.Entries.Values.Select(entry => entry.Landing).OfType<TaskCompletionSource<Made>>()];
        }

        foreach (TaskCompletionSource<Made> waiter in waiting)
        {
            waiter.TrySetCanceled(_process.Lifetime);
        }

        // A write that the run leaves half done is a temporary file that the next run ignores; a short wait keeps the
        // entries that are nearly written.
        WaitForWrites();
    }

    private static Result<IndexedFile> FindDefaultOfType(AssetIndex index, string type, string builtIn) =>
        index.Defaults.TryGetValue(type, out IndexedFile? found)
            ? Result.Success(found)
            : Result.Failure($"no {type} is {type}s/Default or {type}s/Default/Default under {builtIn}.");

    // The type of the indexed assets that have the extension of file.
    private static string? FindTypeByExtension(AssetIndex index, string file) =>
        index
            .ById.Values.FirstOrDefault(asset =>
                string.Equals(
                    Path.GetExtension(asset.Path),
                    Path.GetExtension(file),
                    StringComparison.OrdinalIgnoreCase
                )
            )
            ?.Type;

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
            if (entry.Landing is { } waiter)
                told.Add((waiter, gone));

            unloaded.Add(file.Path);
            loads = loads with { Entries = loads.Entries.Remove(id) };
        }

        return loads;
    }

    // What names a generated asset after its source: the tag, when its generator has one, and the name.
    private static string GetGeneratedName(string tag, string name) => tag.Length == 0 ? name : $"{tag}/{name}";

    // A hash of the source's id and the name, as the id of a generated asset.
    private static ulong GetGeneratedId(ulong source, string name) =>
        XxHash64.HashToUInt64([.. BitConverter.GetBytes(source), .. Encoding.UTF8.GetBytes(name)]);

    // The version of a generated asset: its source's version and its generator's, so that a change to either dirties
    // what was cached of it.
    private static ulong GetGeneratedVersion(ulong source, int generator) =>
        XxHash3.HashToUInt64([.. BitConverter.GetBytes(source), .. BitConverter.GetBytes(generator)]);

    // No part reads the file of asset id yet, and a part that is not made yet may. A generated asset has no file of its
    // own to read.
    private static bool IsWaitingForGem(AssetIndex index, AssetParts parts, ulong id, Type type) =>
        parts.IsWaitingForGems
        && index.ById.TryGetValue(id, out IndexedFile? file)
        && parts.FindImporter(type, file.Path) is null;

    private void RecordPhase(long start, string type, string phase) =>
        _metrics.AssetLoadDurations.RecordSince(
            start,
            _time,
            new KeyValuePair<string, object?>(Metrics.TypeTag, type),
            new KeyValuePair<string, object?>(Metrics.PhaseTag, phase)
        );

    /// <summary>
    /// Asset <paramref name="id"/> as <paramref name="type"/>, at once when it has loaded, else once it has been
    /// imported; asked for by asset <paramref name="dependent"/>'s importer when that is not 0.
    /// </summary>
    private async Task<Made> RequestAsync(
        ulong id,
        ulong dependent,
        Type type,
        AssetImportRun import,
        IProgress<LoadProgress>? progress,
        CancellationToken cancel
    )
    {
        string work = $"Loading {Index.GetName(id)}";
        progress?.Report(new LoadProgress(work, 0, 1));

        Task<Made> answer;
        lock (_gate)
        {
            (Loads, answer) = Request(Index, Loads, id, dependent, type, import, progress);
        }

        Made made = await answer.WaitAsync(cancel).ConfigureAwait(false);
        progress?.Report(new LoadProgress(work, 1, 1));

        return made;
    }

    /// <summary>
    /// Imports asset <paramref name="id"/> as a <typeparamref name="T"/> on a worker, through the cache, and says what
    /// it made.
    /// </summary>
    private async Task<Made> RunImportAsync<T>(
        ulong id,
        IndexedFile file,
        object? importer,
        IProgress<LoadProgress>? progress,
        CancellationToken cancel
    )
        where T : IAsset<T>
    {
        string notAsset = $"{file.Path} is not a {typeof(T).Name}: ";
        if (importer is not IAssetImporter<T> reader)
            return Fail(notAsset + Parts.DescribeMissingPart(typeof(T), file.Path, isExporter: false));

        string typeName = typeof(T).Name;
        int importerVersion = reader.Version;

        // The handles that the import reads and the assets that it finds: what the asset depends on.
        HandleRecord handles = _handles.Start();

        // The version of a file that did not change is known without reading it.
        long start = _metrics.AssetLoadDurations.Start(_time);
        SourceVersions.Lookup lookup = _versions.LookUp(file.File, file.Settings, importerVersion);
        RecordPhase(start, typeName, "version_lookup");
        byte[]? bytes = null;
        if (lookup.Version is not { } version)
        {
            Result<byte[]> read = await ReadSourceAsync(file, typeName, cancel).ConfigureAwait(false);
            if (!read.Ok)
                return Fail(read.Error);

            bytes = read.Value;
            start = _metrics.AssetLoadDurations.Start(_time);
            version = AssetIndex.ComputeVersion(bytes, file.Settings, importerVersion);
            _versions.Remember(lookup, version);
            RecordPhase(start, typeName, "hash");
        }

        Result<object?> import = ReadImport<T>(file.Settings);
        if (!import.Ok)
            return Fail(notAsset + import.Error);

        // What was made of the file before, by its id and version, when its importer has a format for the cache.
        Result<T> imported = await ReadCachedOrCreateAsync(
                id,
                version,
                reader as IAssetCacheFormat<T>,
                typeName,
                ImportAsync,
                cancel
            )
            .ConfigureAwait(false);
        if (!imported.Ok)
            return Fail(imported.Error);

        start = _metrics.AssetLoadDurations.Start(_time);
        await RunGeneratorsAsync(id, version, imported.Value, cancel).ConfigureAwait(false);
        RecordPhase(start, typeName, "generate");

        return new Made(Result.Success<object>(imported.Value), version, handles.Ids);

        async Task<Result<T>> ImportAsync()
        {
            if (bytes is null)
            {
                Result<byte[]> read = await ReadSourceAsync(file, typeName, cancel).ConfigureAwait(false);
                if (!read.Ok)
                    return Result.Failure(read.Error);

                bytes = read.Value;
            }

            long began = _metrics.AssetLoadDurations.Start(_time);
            Result<T> result = await reader
                .ImportAsync(new AssetFile(id, file.Path, bytes, import.Value), progress, cancel)
                .ConfigureAwait(false);
            RecordPhase(began, typeName, "import");

            return result.Ok ? result : Result.Failure(notAsset + result.Error);
        }
    }

    // Reads the .meta settings as the record of the import settings of T, whose defaults fill what the .meta leaves
    // out. A key that the record does not have, or a value of the wrong type, fails.
    private Result<object?> ReadImport<T>(JsonElement settings)
        where T : IAsset<T>
    {
        bool isSet = settings.ValueKind == JsonValueKind.Object && settings.GetPropertyCount() > 0;
        if (T.ImportSettings is not { } type)
        {
            return isSet
                ? Result.Failure($"its .meta sets import settings, which a {typeof(T).Name} does not take.")
                : Result.Success<object?>(null);
        }

        Result<object> read = _json.Read(isSet ? settings : _noSettings, type);
        if (read.Ok)
            return Result.Success<object?>(read.Value);

        string takes = _json.FindJsonType(type) is { Ok: true } jsonType
            ? string.Join(", ", jsonType.Value.Properties.Select(member => member.Name))
            : type.Name;

        return Result.Failure($"its .meta is not a {type.Name}, which takes {takes}: {read.Error}");
    }

    // A new index with the generated assets of the index that it takes the place of. A generated asset is in no
    // directory, so a read of the directories does not find it. Under _gate.
    private AssetIndex KeepGenerated(AssetIndex index) => index with { Generated = Index.Generated };

    // Reads touched again in the asset directories, indexes them again, and makes the changed
    // assets again. Any thread.
    // touched holds asset paths. A held asset is read again when its file
    // changed, it lists a folder that changed, or it was made from one of those. An asset that nothing holds is
    // forgotten. Each asset to make again gets AssetChanged.
    private void Reindex(IReadOnlySet<string> touched)
    {
        List<(TaskCompletionSource<Made> Waiter, Made Gone)> told = [];
        List<string> unloaded = [];
        List<AssetChanged> changes = [];
        int reloading = 0;
        lock (_indexing)
        {
            long start = _metrics.AssetIndexDurations.Start(_time);
            AssetIndex before = Index;
            AssetIndex now = AssetIndex.Create(
                [.. before.Directories.Select(directory => directory.Refresh(_files, _json, touched, _log))],
                _folders.Resources,
                _log
            );
            _metrics.AssetIndexDurations.RecordSince(start, _time);
            lock (_gate)
            {
                now = KeepGenerated(now);
                AssetLoads loads = RemoveGone(Loads, before, now, told, unloaded);
                HashSet<ulong> changed = AssetIndex.Diff(before, now, touched);
                changed.UnionWith(loads.GetListers(touched));
                HashSet<ulong> reload = [.. changed, .. loads.GetMadeFromThese(changed)];
                foreach (ulong id in reload)
                {
                    IndexedFile? file = now.ById.GetValueOrDefault(id) ?? before.ById.GetValueOrDefault(id);
                    changes.Add(
                        new AssetChanged(
                            id,
                            file is not null && _declared.Find(file.Type) is { Ok: true } type ? type.Value.Type : null
                        )
                    );
                }

                foreach (ulong id in reload)
                {
                    if (!loads.Entries.TryGetValue(id, out AssetEntry? entry))
                        continue;

                    // One not read yet reads the file as it is now; one being read is read again as that lands.
                    if (entry.Stage == AssetStage.Wanted)
                        continue;

                    // A loaded asset that nothing holds is let go, not read again: the next ask reads the file as it
                    // is. A failed one is read again, so its asker hears when it loads.
                    if (entry.Stage == AssetStage.Loaded && entry.GetValue() is null && entry.Error.Length == 0)
                    {
                        unloaded.Add(now.GetName(id));
                        loads = loads with { Entries = loads.Entries.Remove(id) };

                        continue;
                    }

                    reloading++;
                    loads =
                        entry.Stage == AssetStage.Loaded
                            ? StartRead(now, loads, id, entry)
                            : loads with
                            {
                                Entries = loads.Entries.SetItem(id, entry with { IsStale = true }),
                            };
                }

                Index = now;
                Loads = loads;
            }
        }

        // Tell what is gone, not under _gate.
        foreach ((TaskCompletionSource<Made> waiter, Made gone) in told)
        {
            waiter.TrySetResult(gone);
        }

        foreach (string asset in unloaded)
        {
            _log.Verbose($"Unloaded {asset}.");
        }

        foreach (AssetChanged change in changes)
        {
            _events.Publish(change);
        }

        if (reloading > 0)
            _log.Info($"Reloading {reloading} assets.");
    }

    // Adds part, unless another part takes one of its files already, until the subscription is disposed. Each asset
    // that waited for an importer of its file starts.
    private Subscription RegisterPart(AssetFilePart part)
    {
        AssetFilePart? other;
        lock (_gate)
        {
            other = Parts.FileParts.FirstOrDefault(part.HasClashWith);
            if (other is null)
            {
                Parts = Parts with { FileParts = Parts.FileParts.Add(part) };
                Loads = StartWanted(Index, Loads);
            }
        }

        if (other is not null)
        {
            string verb = part.IsExporter ? "writes" : "reads";
            _log.Error(
                $"{GemName.Get(part.Part.GetType())} {verb} {part.Type.Name}s that end in "
                    + $"{string.Join(", ", part.Extensions)}, and {GemName.Get(other.Part.GetType())} {verb} one of them "
                    + "already, so it does not."
            );

            return new Subscription(static () => { });
        }

        return new Subscription(() =>
        {
            lock (_gate)
            {
                Parts = Parts with { FileParts = Parts.FileParts.Remove(part) };
            }
        });
    }

    // The generator of tag that makes a TMade from a T, when the tag is empty or source has it, else null.
    private IAssetGenerator<T, TMade>? FindGenerator<T, TMade>(IndexedFile source, string tag)
        where T : IAsset<T>
        where TMade : IAsset<TMade> =>
        tag.Length == 0 || source.Tags.Contains(tag)
            ? Parts
                .Generators.Select(held => held.Tag == tag ? held.Generator as IAssetGenerator<T, TMade> : null)
                .FirstOrDefault(generator => generator is not null)
            : null;

    // The version that a load of asset gets, when it is known without a read of its file: the version it loaded at,
    // the record of its file, or for a generated asset the known version of its source; null when none knows it.
    private ulong? FindKnownVersion<T>(AssetHandle<T> asset)
        where T : IAsset<T>
    {
        // An asset that loads again is not yet what its file holds now.
        if (
            Loads.Entries.TryGetValue(asset.Id, out AssetEntry? entry)
            && entry is { Stage: AssetStage.Loaded, Current: { } kept }
        )
        {
            return kept.Version;
        }

        if (Index.Generated.TryGetValue(asset.Id, out GeneratedAsset? generated))
            return generated.FindKnownVersion();

        // A file that no importer reads as a T has no version.
        return
            Index.ById.TryGetValue(asset.Id, out IndexedFile? file)
            && Parts.FindImporter(typeof(T), file.Path) is IAssetImporter<T> reader
            ? _versions.LookUp(file.File, file.Settings, reader.Version).Version
            : null;
    }

    private Result<AssetType> FindType(ulong id)
    {
        if (Index.FindFile(id) is not { } indexed)
            return Result.Failure($"no asset has the id {id}.");

        Result<AssetType> type = _declared.Find(indexed.Type);

        return type.Ok ? type : Result.Failure($"{indexed.Path} is a {indexed.Type}: {type.Error}");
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
        FinishAsync(write).FireAndForget(_log);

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

    // What the cache holds of asset id at version in format; else what create gives, which goes to the cache as the
    // caller goes on. With no format, it is what create gives.
    private async Task<Result<T>> ReadCachedOrCreateAsync<T>(
        ulong id,
        ulong version,
        IAssetCacheFormat<T>? format,
        string type,
        Func<Task<Result<T>>> create,
        CancellationToken cancel
    )
    {
        if (format is null)
            return await create().ConfigureAwait(false);

        long start = _metrics.AssetLoadDurations.Start(_time);
        Result<T> cached = await _assetCache.ReadAsync(id, version, format, cancel).ConfigureAwait(false);
        RecordPhase(start, type, "cache_read");
        if (cached.Ok)
            return cached;

        Result<T> made = await create().ConfigureAwait(false);
        if (made.Ok)
            KeepWriting(_assetCache.WriteAsync(id, version, made.Value, format, CancellationToken.None));

        return made;
    }

    // Generated asset id from the cache, else made from source with the generator of tag and cached.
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
        string path = Index.GetName(id);
        string type = typeof(TMade).Name;
        // It is made from its source, so a change to the source makes it again, also when it is read from the cache, and
        // when the source is gone now and comes back.
        lock (_gate)
        {
            Loads = Loads.AddMadeFrom(id, source.Id);
        }

        if (Index.FindFile(source.Id) is not { } file || FindGenerator<T, TMade>(file, tag) is not { } generator)
            return Fail($"{path} was not made: no generator of the tag \"{tag}\" makes a {type} from it.");

        // The version of a source that is as it was is known without a load of it. The cache then gives what was made
        // of it, and the source does not load.
        Made? loaded = null;
        if (FindKnownVersion(source) is not { } sourceVersion)
        {
            Made first = await LoadSourceAsync().ConfigureAwait(false);
            if (!first.Value.Ok)
                return Fail($"{path} was not made: {first.Value.Error}");

            loaded = first;
            sourceVersion = first.Version;
        }

        ulong version = GetGeneratedVersion(sourceVersion, generator.Version);
        Result<TMade> made = await ReadCachedOrCreateAsync(id, version, generator, type, GenerateAsync, cancel)
            .ConfigureAwait(false);
        if (!made.Ok)
            return Fail($"{path} was not made: {made.Error}");

        await RunGeneratorsAsync(id, version, made.Value, cancel).ConfigureAwait(false);

        return new Made(Result.Success<object>(made.Value), version, []);

        Task<Made> LoadSourceAsync() => RequestAsync(source.Id, id, typeof(T), RunImportAsync<T>, null, cancel);

        async Task<Result<TMade>> GenerateAsync()
        {
            Made from = loaded ?? await LoadSourceAsync().ConfigureAwait(false);
            if (!from.Value.Ok)
                return Result.Failure(from.Value.Error);

            // What is made of a newer source must not go to the cache under the version of the older one. The change
            // of the source makes this asset again.
            if (from.Version != sourceVersion)
                return Result.Failure($"{Index.GetName(source.Id)} changed while it loaded.");

            long start = _metrics.AssetLoadDurations.Start(_time);
            Result<TMade> generated = generator.Generate((T)from.Value.Value, Index.GetName(source.Id), name);
            RecordPhase(start, type, "generate");

            return generated;
        }
    }

    // Caches the one asset that generator, which has no tag, makes of asset, unless the cache has it. The load of the
    // asset lands after the write, so a load of the generated asset then reads the entry.
    private async Task GenerateOnImportAsync<T, TMade>(
        IAssetGenerator<T, TMade> generator,
        ulong source,
        ulong sourceVersion,
        T asset,
        CancellationToken cancel
    )
        where T : IAsset<T>
        where TMade : IAsset<TMade>
    {
        string name = typeof(TMade).Name;
        ulong id = GetGeneratedId(source, GetGeneratedName(generator.Tag, name));
        ulong version = GetGeneratedVersion(sourceVersion, generator.Version);
        if (_assetCache.Has(id, version, generator))
            return;

        Result<TMade> made = generator.Generate(asset, Index.GetName(source), name);
        if (made.Ok)
            await _assetCache.WriteAsync(id, version, made.Value, generator, cancel).ConfigureAwait(false);
    }

    // The bytes of the file of an asset that loads as a type, or why they could not be read.
    private async Task<Result<byte[]>> ReadSourceAsync(IndexedFile file, string type, CancellationToken cancel)
    {
        long start = _metrics.AssetLoadDurations.Start(_time);
        Result<byte[]> read = await _files.ReadBytesAsync(file.File, cancel).ConfigureAwait(false);
        if (!read.Ok)
            return Result.Failure($"{file.Path} was not read: {read.Error}");

        RecordPhase(start, type, "read");

        return read;
    }

    // Runs each generator with no tag on the asset, so that the cache has what each makes of it.
    private async Task RunGeneratorsAsync<T>(ulong id, ulong version, T asset, CancellationToken cancel)
        where T : IAsset<T>
    {
        // They only read the asset, so they run together.
        IEnumerable<AssetGenerator> generators = Parts.Generators.Where(static generator =>
            generator.Tag.Length == 0 && generator.Source == typeof(T)
        );
        await Task.WhenAll(
                generators.Select(generator => Task.Run(() => generator.RunOnEach(id, version, asset, cancel), cancel))
            )
            .ConfigureAwait(false);
    }

    // Loads each of files whose type Magic or a gem reads.
    private async Task<Result<ImmutableArray<ulong>>> BakeAsync(
        IEnumerable<IndexedFile> files,
        IProgress<LoadProgress>? progress,
        CancellationToken cancel
    )
    {
        AssetParts parts = Parts;
        ImmutableArray<ulong> readable =
        [
            .. files
                .Where(file =>
                    _declared.Find(file.Type) is { Ok: true } type
                    && parts.FindImporter(type.Value.Type, file.Path) is not null
                )
                .Select(file => file.Id),
        ];

        Result<object>[] made = await Task.WhenAll(readable.Select(id => LoadAsync(id, progress, cancel)))
            .ConfigureAwait(false);
        string[] errors = [.. made.Where(one => !one.Ok).Select(one => one.Error)];

        return errors.Length == 0 ? Result.Success(readable) : Result.Failure(string.Join(" ", errors));
    }

    // What a request for asset id as type gets, and loads with the request recorded. Under _gate.
    private (AssetLoads, Task<Made>) Request(
        AssetIndex index,
        AssetLoads loads,
        ulong id,
        ulong dependent,
        Type type,
        AssetImportRun import,
        IProgress<LoadProgress>? progress
    )
    {
        if (_process.Lifetime.IsCancellationRequested)
            return (loads, Task.FromCanceled<Made>(_process.Lifetime));

        if (dependent != 0)
        {
            if (id == dependent || loads.IsMadeFrom(id, dependent))
            {
                string name = index.GetName(dependent);

                return (
                    loads,
                    Task.FromResult(Fail($"{name} depends on itself: something it loads as it is made loads it."))
                );
            }

            // Recorded as what the dependent is made from, so it is made again when this is.
            loads = loads.AddMadeFrom(dependent, id);
        }

        // Kept as a failed entry, so Reindex reads it, and its asker hears, once a file with the id is added.
        if (index.FindFile(id) is not { } file)
        {
            Made none = Fail($"no asset has the id {id}.");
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
        {
            return (
                loads,
                Task.FromResult(Fail($"{file.Path} is loaded as a {entry.Type.Name}, so it is not a {type.Name}."))
            );
        }

        if (entry is { Stage: AssetStage.Loaded })
        {
            if (entry.GetOutcome() is { } outcome)
                return (loads, Task.FromResult(outcome));

            // What it made was let go: it is read again, as one never asked for is.
            entry = null;
        }

        TaskCompletionSource<Made> waiter =
            entry?.Landing ?? new TaskCompletionSource<Made>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (entry is not null)
        {
            entry = entry with { Landing = waiter };

            return (loads with { Entries = loads.Entries.SetItem(id, entry) }, waiter.Task);
        }

        // A generated asset is made by its generator.
        entry = new AssetEntry
        {
            Type = type,
            Import = index.Generated.TryGetValue(id, out GeneratedAsset? generated) ? generated.Create : import,
            Stage = AssetStage.Wanted,
            Progress = progress,
            Landing = waiter,
        };
        loads = loads with { Entries = loads.Entries.SetItem(id, entry) };

        return (IsWaitingForGem(index, Parts, id, type) ? loads : StartRead(index, loads, id, entry), waiter.Task);
    }

    // Starts the read of each wanted asset that no longer waits for a gem. Under _gate.
    private AssetLoads StartWanted(AssetIndex index, AssetLoads loads)
    {
        foreach ((ulong id, AssetEntry entry) in loads.Entries)
        {
            if (entry.Stage == AssetStage.Wanted && !IsWaitingForGem(index, Parts, id, entry.Type))
                loads = StartRead(index, loads, id, entry);
        }

        return loads;
    }

    // Starts the read of asset id on a worker. It forgets what the asset was made from, because the read records
    // that again. Under _gate.
    private AssetLoads StartRead(AssetIndex index, AssetLoads loads, ulong id, AssetEntry entry)
    {
        IndexedFile file =
            index.FindFile(id) ?? throw new InvalidOperationException($"No asset has the id {id} to read.");
        object? importer = Parts.FindImporter(entry.Type, file.Path);
        CancellationToken cancel = _process.Lifetime;
        Task.Run(() => ReadFileAsync(id, entry, file, importer, cancel), cancel).FireAndForget(_log);

        return loads with
        {
            Entries = loads.Entries.SetItem(
                id,
                entry with
                {
                    Stage = AssetStage.Loading,
                    IsStale = false,
                    DependsOn = [],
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
        CancellationToken cancel
    )
    {
        _log.Verbose($"Loading {file.Path}.");
        long start = _time.GetTimestamp();
        Made made;
        try
        {
            made = await entry.Import(id, file, importer, entry.Progress, cancel).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // A cancel as the run ends lands too, and is dropped there with the run's lifetime ended.
            made = Fail($"{file.Path} is not a {entry.Type.Name}: its importer threw: {ex}");
        }

        if (made.Value.Ok)
        {
            _log.Verbose(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Loaded {file.Path}, a {entry.Type.Name}, in {_time.GetElapsedTime(start).TotalMilliseconds:F0} ms."
                )
            );
        }

        Land(id, made);
    }

    // Takes in what the read of asset id made, and tells its waiters. A failed reload keeps what loaded before, and a
    // read whose file changed meanwhile starts again.
    private void Land(ulong id, Made made)
    {
        AssetEntry? entry;
        AssetEntry done;
        object? before;
        lock (_gate)
        {
            if (!Loads.Entries.TryGetValue(id, out entry) || _process.Lifetime.IsCancellationRequested)
                return;

            if (entry.IsStale)
            {
                Loads = StartRead(Index, Loads, id, entry);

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

            done = done with { Stage = AssetStage.Loaded, Landing = null };
            Loads = Loads with { Entries = Loads.Entries.SetItem(id, done) };
            if (made.Value.Ok)
                Loads = Loads.AddHandles(id, made.Handles);
        }

        if (!made.Value.Ok && before is not null)
            _log.Error($"{made.Value.Error} What loaded before stays in use.");

        // The waiters get what was made, held here, as the entry holds it only weakly; or what loaded before, a failed
        // reload's.
        Made outcome = made.Value.Ok ? made : done.GetOutcome() ?? made;
        entry.Landing?.TrySetResult(outcome);
    }
}
