using System.Collections.Immutable;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using Magic.Debugging;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Events;
using Magic.Media;
using Magic.Resources.Components;
using Magic.Threading;
using Magic.Utils;

namespace Magic.Worlds;

/// <summary>
/// The game world: its entities, the domains that some of them come from, and its time.
/// </summary>
/// <remarks>
/// Its entities are in the ECS that a gem gives (<see cref="Entities"/>). The world loads nothing by itself but the
/// domains without bounds of the realm that it opens: a gem or a script loads and unloads each other
/// domain, such as a gem that streams the ones with bounds. Make each call on the game
/// thread, but <see cref="LoadAsync"/>, <see cref="OpenAsync"/>, <see cref="SpawnAsync"/> and
/// <see cref="RestoreAsync"/>, which any thread can call.
/// </remarks>
public sealed class World : IWorldSettings
{
    private const string NoPersistence =
        "no gem that the project lists keeps the world (IWorldPersistence), so nothing is saved and a restart keeps "
        + "no world state.";

    private readonly Assets _assets;

    private readonly EventCoordinator _events;

    private readonly Threads _threads;

    private readonly Metrics _metrics;

    private readonly IWorldPersistence? _persistence;

    private readonly TimeProvider _time;

    private readonly Log _log;

    // The load of each domain that is on its way, by the domain and its position. Under its own lock.
    private readonly Dictionary<(AssetHandle<Domain>, Vector3), Task<Result<LoadedDomain>>> _loads = [];

    // The loads that run now. Any thread.
    private int _loading;

    internal World(
        Assets assets,
        EventCoordinator events,
        Threads threads,
        Metrics metrics,
        MaterialSets materialSets,
        ScriptValueSets scriptValueSets,
        IEcs ecs,
        IWorldPersistence? persistence,
        TimeProvider time,
        Log log
    )
    {
        _assets = assets;
        _events = events;
        _threads = threads;
        _metrics = metrics;
        MaterialSets = materialSets;
        ScriptValueSets = scriptValueSets;
        Entities = ecs;
        _persistence = persistence;
        _time = time;
        _log = log;
    }

    /// <summary>
    /// The entities of the world.
    /// </summary>
    public IEcs Entities { get; }

    /// <summary>
    /// The lists of materials that the renderers of the world name.
    /// </summary>
    public MaterialSets MaterialSets { get; }

    /// <summary>
    /// The sets of values that the scripts of the world name.
    /// </summary>
    public ScriptValueSets ScriptValueSets { get; }

    /// <summary>
    /// The realm that is open; null when none is.
    /// </summary>
    public LoadedRealm? Realm { get; private set; }

    /// <summary>
    /// The domains that are loaded, in the order that they came.
    /// </summary>
    public ImmutableArray<LoadedDomain> Domains { get; private set; } = [];

    /// <summary>
    /// Whether a realm opens or a save is put back now. A domain that a gem streams in does not count.
    /// </summary>
    /// <remarks>
    /// Any thread can read it.
    /// </remarks>
    public bool IsLoading => Volatile.Read(ref _loading) > 0;

    /// <summary>
    /// The start of the run's world: the world that the last run saved, or the entry point.
    /// </summary>
    /// <remarks>
    /// It ends when the first realm is open, so a CLI can hold the typed lines until then.
    /// </remarks>
    public Task Started { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Whether the time of the world stands still, with no fixed steps, from the next frame.
    /// </summary>
    public bool IsPaused { get; set; }

    /// <summary>
    /// How fast the time of the world runs against real time, from the next frame.
    /// </summary>
    /// <remarks>
    /// A value below 0 is 0.
    /// </remarks>
    public float TimeScale
    {
        get;
        set => field = Math.Max(value, 0);
    } = 1;

    // How fast the time of the world runs in the next frame.
    internal float FrameTimeScale => IsPaused ? 0 : TimeScale;

    // The parts of the gems that hold state of the entities outside their components. The gems of the run give them
    // one time, when all are made.
    internal ImmutableArray<IHookIntoWorldSave> SaveHooks { get; set; } = [];

    /// <summary>
    /// Loads <paramref name="domain"/> and makes its entities, with the positions of its file starting at
    /// <paramref name="position"/>.
    /// </summary>
    /// <remarks>
    /// The world can hold many domains at the same time, and one domain at more than one position. A domain that is
    /// there at the position, or that loads there, is not loaded a second time: the call gives that one. When the file
    /// of the domain changes, its entities are made again, and what the game changed in them is lost. It returns why
    /// not when the domain does not load.
    /// </remarks>
    public Task<Result<LoadedDomain>> LoadAsync(
        AssetHandle<Domain> domain,
        Vector3 position,
        IProgress<LoadProgress>? progress,
        CancellationToken cancel
    )
    {
        lock (_loads)
        {
            foreach (LoadedDomain loaded in Domains)
            {
                if (loaded.Asset == domain && loaded.Position == position)
                    return Task.FromResult(Result.Success(loaded));
            }

            if (_loads.TryGetValue((domain, position), out Task<Result<LoadedDomain>>? load))
                return load;

            // A load that ended at once took itself out of _loads before this line, so it does not go in.
            load = LoadNewAsync(domain, position, progress, cancel);
            if (!load.IsCompleted)
                _loads[(domain, position)] = load;

            return load;
        }
    }

    /// <summary>
    /// Opens <paramref name="realm"/> in place of the open realm and of each loaded domain.
    /// </summary>
    /// <remarks>
    /// It loads each domain of the realm that has no bounds, at the origin. It loads none of the ones with bounds: a gem
    /// that streams the world does. The entities that the game made stay, and so does each global. It returns why not when the
    /// realm does not load. Then the world stays as it was. A domain of the realm that does not load is logged.
    /// </remarks>
    public async Task<Result> OpenAsync(
        AssetHandle<Realm> realm,
        IProgress<LoadProgress>? progress,
        CancellationToken cancel
    )
    {
        Interlocked.Increment(ref _loading);
        try
        {
            return await OpenCountedAsync(realm, progress, cancel).ConfigureAwait(false);
        }
        finally
        {
            Interlocked.Decrement(ref _loading);
        }
    }

    /// <summary>
    /// Destroys the entities of <paramref name="domain"/>, also those that the game changed.
    /// </summary>
    /// <remarks>
    /// An entity with the tag <see cref="Tag.Global"/> stays, as an entity that the game made. It does nothing when the
    /// domain is not loaded.
    /// </remarks>
    public void Unload(LoadedDomain domain)
    {
        if (!Domains.Contains(domain))
            return;

        Domains = Domains.Remove(domain);
        List<Entity> leaving = [];
        foreach (Entity entity in domain.Entities)
        {
            if (Entities.IsAlive(entity) && !IsGlobal(entity))
                leaving.Add(entity);
        }

        Entities.DestroyMany(CollectionsMarshal.AsSpan(leaving));
        domain.Entities = [];
    }

    /// <summary>
    /// Closes the realm and unloads each domain. The entities that the game made stay, and so does each global.
    /// </summary>
    public void UnloadAll()
    {
        Realm = null;
        foreach (LoadedDomain domain in Domains)
        {
            Unload(domain);
        }
    }

    /// <summary>
    /// Loads <paramref name="domain"/>, puts it in the world at <paramref name="at"/>, and returns its entities.
    /// </summary>
    /// <remarks>
    /// The caller destroys the entities. They belong to no domain, so no unload takes them. It returns why not when the
    /// domain does not load. For a single entity, use <see cref="IEcs.Create"/>.
    /// </remarks>
    public async Task<Result<ImmutableArray<Entity>>> SpawnAsync(
        AssetHandle<Domain> domain,
        Transform at,
        IProgress<LoadProgress>? progress,
        CancellationToken cancel
    )
    {
        Result<Domain> loaded = await _assets.LoadAsync(domain, progress, cancel).ConfigureAwait(false);
        if (!loaded.Ok)
            return Result.Failure(loaded.Error);

        await _threads.Enter(EngineThread.Game);

        return Result.Success(CreateEntities(Placement.GetEntities(loaded.Value.Parts, at)));
    }

    /// <summary>
    /// Returns the world as bytes, which <see cref="RestoreAsync"/> puts back. A save is these bytes in a file.
    /// </summary>
    /// <remarks>
    /// It returns why not when no gem keeps the world. A later run of the same gems can read the bytes.
    /// </remarks>
    public Result<byte[]> Save()
    {
        if (_persistence is not { } persistence)
            return Result.Failure(NoPersistence);

        foreach (IHookIntoWorldSave hook in SaveHooks)
        {
            hook.OnWorldSaving();
        }

        Result<byte[]> saved = persistence.Save(this);

        // The hooks gave each script a new set of values, so the sets of the save before are held by no entity now.
        Flush();

        return saved;
    }

    /// <summary>
    /// Puts the world back as the <paramref name="bytes"/> of <see cref="Save"/> hold it, in place of everything in the
    /// world, globals too.
    /// </summary>
    /// <remarks>
    /// It returns why not when no gem keeps the world, or the gem refuses the bytes. Then the world stays as it was.
    /// </remarks>
    public async Task<Result> RestoreAsync(byte[] bytes, IProgress<LoadProgress>? progress, CancellationToken cancel)
    {
        if (_persistence is not { } persistence)
            return Result.Failure(NoPersistence);

        Interlocked.Increment(ref _loading);
        try
        {
            return await persistence.RestoreAsync(this, bytes, progress, cancel).ConfigureAwait(false);
        }
        finally
        {
            Interlocked.Decrement(ref _loading);
        }
    }

    /// <summary>
    /// The part of its file that made each entity of the loaded domains, and where the domain put it.
    /// </summary>
    /// <remarks>
    /// The entity itself can have moved or changed since its domain loaded.
    /// </remarks>
    public Dictionary<Entity, PlacedPart> GetPlaced()
    {
        Dictionary<Entity, PlacedPart> placed = [];
        foreach (LoadedDomain domain in Domains)
        {
            ImmutableArray<PlacedPart> parts = Placement.PlaceParts(domain.Parts, ToTransform(domain.Position));
            for (int i = 0; i < parts.Length; i++)
            {
                placed[domain.Entities[i]] = parts[i];
            }
        }

        return placed;
    }

    /// <summary>
    /// Frees the script values that no entity holds.
    /// </summary>
    public void Flush()
    {
        HashSet<ScriptValues> held = [];
        foreach (EcsChunk<ScriptContainer> chunk in Entities.Query<ScriptContainer>())
        {
            foreach (ref readonly ScriptContainer scripts in chunk.First)
            {
                foreach (ScriptSlot slot in scripts)
                {
                    held.Add(slot.Values);
                }
            }
        }

        ScriptValueSets.FreeUnheld(held);
    }

    // Makes the entities of each domain again whose file changed, and frees the material sets that no renderer holds.
    // The run calls it on the game thread when each frame starts, before the hooks of the gems.
    internal void Pump()
    {
        foreach (AssetChanged asset in _events.GetTaken<AssetChanged>())
        {
            // A changed realm opens again, so its domains are those of the file.
            if (asset.Type == typeof(Realm) && Realm?.Asset.Id == asset.Id)
                OpenAsync(Realm.Asset, null, CancellationToken.None).FireAndForget(_log);

            if (asset.Type != typeof(Domain))
                continue;

            foreach (LoadedDomain domain in Domains.Where(domain => domain.Asset.Id == asset.Id))
            {
                ReloadAsync(domain).FireAndForget(_log);
            }
        }

        MaterialSets.SweepIfDue(Entities);
    }

    // Puts back the world that the last run saved, or else loads the entry point, as Started. The default domain
    // loads when the project names no entry point or its own does not load.
    internal void Start(
        Result<byte[]>? saved,
        AssetHandle<Realm> entryPoint,
        IProgress<LoadProgress>? progress,
        CancellationToken cancel
    )
    {
        Started = StartAsync(saved, entryPoint, progress, cancel);
        Started.FireAndForget(_log);
    }

    private static Transform ToTransform(Vector3 position) => new() { Position = position };

    private async Task<Result> OpenCountedAsync(
        AssetHandle<Realm> realm,
        IProgress<LoadProgress>? progress,
        CancellationToken cancel
    )
    {
        Result<Realm> read = await _assets.LoadAsync(realm, progress, cancel).ConfigureAwait(false);
        if (!read.Ok)
            return Result.Failure(read.Error);

        await _threads.Enter(EngineThread.Game);
        UnloadAll();
        Realm = new LoadedRealm(realm, read.Value.Domains);
        AssetHandle<Domain>[] always =
        [
            .. Realm.Domains.Where(static domain => domain.Bounds is null).Select(static domain => domain.Domain),
        ];
        Result<LoadedDomain>[] loaded = await Task.WhenAll(
                always.Select(domain => LoadAsync(domain, Vector3.Zero, progress, cancel))
            )
            .ConfigureAwait(false);
        for (int i = 0; i < loaded.Length; i++)
        {
            if (!loaded[i].Ok)
                _log.Error($"{_assets.GetPath(always[i]) ?? "A domain"} of the realm did not load: {loaded[i].Error}");
        }

        return Result.Success();
    }

    private async Task<Result<LoadedDomain>> LoadNewAsync(
        AssetHandle<Domain> domain,
        Vector3 position,
        IProgress<LoadProgress>? progress,
        CancellationToken cancel
    )
    {
        long start = _metrics.WorldLoadDurations.Start(_time);
        try
        {
            Result<Domain> read = await _assets.LoadAsync(domain, progress, cancel).ConfigureAwait(false);
            if (!read.Ok)
                return Result.Failure(read.Error);

            await _threads.Enter(EngineThread.Game);
            LoadedDomain loaded = new(domain, position, read.Value.Parts);
            loaded.Entities = CreateEntities(Placement.GetEntities(loaded.Parts, ToTransform(position)));
            Domains = Domains.Add(loaded);
            _log.Info($"Loaded {_assets.GetPath(domain)}: {loaded.Entities.Length} entities.");

            return Result.Success(loaded);
        }
        finally
        {
            lock (_loads)
            {
                _loads.Remove((domain, position));
            }

            _metrics.WorldLoadDurations.RecordSince(
                start,
                _time,
                new KeyValuePair<string, object?>(Metrics.PhaseTag, "load_domain")
            );
        }
    }

    private async Task StartAsync(
        Result<byte[]>? saved,
        AssetHandle<Realm> entryPoint,
        IProgress<LoadProgress>? progress,
        CancellationToken cancel
    )
    {
        Interlocked.Increment(ref _loading);
        try
        {
            if (saved is { } kept)
            {
                Result restored = kept.Ok
                    ? await RestoreAsync(kept.Value, progress, cancel).ConfigureAwait(false)
                    : kept;
                if (restored.Ok)
                    return;

                _log.Warn($"The world starts from the entry point: it was not put back: {restored.Error}");
            }

            AssetHandle<Realm> fallback = _assets.GetDefault<Realm>();
            AssetHandle<Realm> first = entryPoint == AssetHandle<Realm>.None ? fallback : entryPoint;
            Result opened = await OpenAsync(first, progress, cancel).ConfigureAwait(false);
            if (opened.Ok)
                return;

            _log.Error($"{_assets.GetPath(first) ?? "The entry point"} did not open: {opened.Error}");
            if (first == fallback)
                return;

            Result second = await OpenAsync(fallback, progress, cancel).ConfigureAwait(false);
            if (!second.Ok)
                _log.Error($"The default realm did not open either: {second.Error}");
        }
        finally
        {
            Interlocked.Decrement(ref _loading);
        }
    }

    // The load waits for the file as it is now. A file that does not read keeps the entities that it made before.
    private async Task ReloadAsync(LoadedDomain domain)
    {
        Result<Domain> read = await _assets.LoadAsync(domain.Asset, null, CancellationToken.None).ConfigureAwait(false);
        await _threads.Enter(EngineThread.Game);
        if (!read.Ok || !Domains.Contains(domain))
            return;

        Entities.DestroyMany([.. domain.Entities.Where(Entities.IsAlive)]);
        domain.Parts = read.Value.Parts;
        domain.Entities = CreateEntities(Placement.GetEntities(domain.Parts, ToTransform(domain.Position)));
        _log.Info($"{_assets.GetPath(domain.Asset)} has {domain.Entities.Length} entities now.");
    }

    private bool IsGlobal(Entity entity) => Entities.Has<Tags>(entity) && Entities.Get<Tags>(entity).Has(Tag.Global);

    private ImmutableArray<Entity> CreateEntities(ImmutableArray<ImmutableArray<IComponent>> entities)
    {
        Entity[] created = new Entity[entities.Length];
        Entities.CreateMany(entities.AsSpan(), created);

        return ImmutableCollectionsMarshal.AsImmutableArray(created);
    }
}
