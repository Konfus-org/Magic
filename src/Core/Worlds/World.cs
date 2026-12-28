using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using Magic.Debugging;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Events;
using Magic.Files;
using Magic.Gem;
using Magic.Media;
using Magic.Threading;
using Magic.Utils;

namespace Magic.Worlds;

/// <summary>
/// A prefab a domain places, where, and the prefab as it was read.
/// </summary>
internal readonly record struct PlacedPrefab(AssetHandle<Prefab> Handle, Transform At, Prefab Prefab);

/// <summary>
/// A domain, as it was read, and the prefabs it places.
/// </summary>
internal readonly record struct DomainRead(
    AssetHandle<Domain> Handle,
    Domain Domain,
    ImmutableArray<PlacedPrefab> Prefabs
);

/// <summary>
/// The game world: what is in it, the one place to load content into it, and the way to its entities.
/// </summary>
/// <remarks>
/// Each entity call goes to the ECS that a gem gives. Content comes and goes one load at a time. Each entity that a
/// domain placed has its <see cref="Owner"/>, for saves and for when the domain opens again. An entity that was spawned
/// from a prefab follows its file in the same way. Make entity calls on the game thread. Make the other calls on any
/// thread.
/// </remarks>
public sealed class World : Disposable, IEcs, IWorldSettings
{
    private const string NoEcs =
        "no gem that the project lists provides the ECS (IEcs), so the world holds no entities.";

    private const string NoSaveSerializer =
        "no gem that the project lists provides the save serializer (ISaveSerializer), so nothing is saved and a restart keeps no world state.";

    private readonly Assets _assets;

    private readonly EventCoordinator _events;

    private readonly Threads _threads;

    private readonly App _app;

    private readonly Metrics _metrics;

    private readonly SavedWorld _saved;

    private readonly Log _log;

    private readonly JsonDialect _json;

    // Held while work on the world runs, so that the work runs in turn.
    private readonly SemaphoreSlim _turn;

    // Each open domain as it was read, which a save and a reopen compare the entities with. Game thread.
    private readonly Dictionary<AssetHandle<Domain>, DomainRead> _read = [];

    // Each prefab that entities of the world were spawned from, as they took it up last, which a save and a change of
    // its file compare them with. Work that holds the turn adds on any thread, and a save can read at the same time.
    private readonly ConcurrentDictionary<AssetHandle<Prefab>, Prefab> _spawnedFrom = [];

    private readonly IEcs? _ecs;

    private readonly ISaveSerializer? _serializer;

    private readonly TimeProvider _time;

    private volatile LoadingText? _loading;

    // Pump completes it when the next frame starts, and replaces it for the frame after. Game thread.
    private TaskCompletionSource _frameStarting = new();

    // The writes of the saves so far. Each reads the material sets and the script values of the world that it took. Game
    // thread.
    private Task _saving = Task.CompletedTask;

    // The number of the last spawn. Work that holds the turn uses it.
    private int _lastSpawn;

    // Counts the frames of the game thread, for the settle limit. Game thread.
    private uint _frame;

    internal World(
        Assets assets,
        EventCoordinator events,
        Threads threads,
        App app,
        Metrics metrics,
        MaterialSets materialSets,
        ScriptValueSets scriptValueSets,
        JsonDialect json,
        IEcs? ecs,
        ISaveSerializer? serializer,
        SavedWorld saved,
        TimeProvider time,
        Log log
    )
    {
        _saved = saved;
        _assets = assets;
        _events = events;
        _threads = threads;
        _app = app;
        _metrics = metrics;
        _log = log;
        MaterialSets = materialSets;
        ScriptValueSets = scriptValueSets;
        _json = json;
        _ecs = ecs;
        _serializer = serializer;
        _time = time;
        _turn = Track(new SemaphoreSlim(1, 1));
    }

    /// <summary>
    /// The lists of materials that the renderers of the world name.
    /// </summary>
    public MaterialSets MaterialSets { get; }

    /// <summary>
    /// The sets of values that the scripts of the world name.
    /// </summary>
    public ScriptValueSets ScriptValueSets { get; }

    /// <summary>
    /// Whether a domain or a saved world replaces what is in the world, from the first fade until the last.
    /// </summary>
    public bool IsLoading { get; private set; }

    /// <summary>
    /// The start of the run's world: the world that the last run saved, or the entry point.
    /// </summary>
    /// <remarks>
    /// It ends when the first domain is open, so a CLI can hold the typed lines until then.
    /// </remarks>
    public Task Started { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// What the load that runs loads and does now, as a debug UI shows it; null while none runs.
    /// </summary>
    /// <remarks>
    /// Any thread can read it.
    /// </remarks>
    public LoadingText? Loading => _loading;

    /// <summary>
    /// Whether the time of the world stands still, with no fixed steps, from the next frame.
    /// </summary>
    /// <remarks>
    /// It is ignored while the loading screen shows, because the gems can need steps to get ready. While the world is
    /// hidden, its time stands still however it is set.
    /// </remarks>
    public bool IsPaused { get; set; }

    /// <summary>
    /// How fast the time of the world runs against real time, from the next frame.
    /// </summary>
    /// <remarks>
    /// A value below 0 is 0. It is ignored while the loading screen shows or the world is hidden.
    /// </remarks>
    public float TimeScale
    {
        get;
        set => field = Math.Max(value, 0);
    } = 1;

    /// <summary>
    /// The seconds that the gems get to settle what a load brought, before the world shows as it is.
    /// </summary>
    /// <remarks>
    /// The settle ends when this limit and <see cref="SettleLimitFrames"/> both pass: a gem that never settles ends
    /// it, a low frame rate alone does not.
    /// </remarks>
    public double SettleLimitSec
    {
        get;
        set => field = Math.Max(value, 0);
    } = 5;

    /// <summary>
    /// The frames that the gems get to settle what a load brought, before the world shows as it is.
    /// </summary>
    public int SettleLimitFrames
    {
        get;
        set => field = Math.Max(value, 0);
    } = 120;

    /// <summary>
    /// The domains open, in the order they came.
    /// </summary>
    /// <remarks>
    /// It is empty while the loading screen shows.
    /// </remarks>
    public ImmutableArray<AssetHandle<Domain>> Domains { get; private set; } = [];

    // The parts of the gems that hook into a save of the world, and into the loading of a domain. The gems of the run
    // give them one time, when all are made. Game thread.
    internal ImmutableArray<IHookIntoWorldSave> SaveHooks { get; set; } = [];

    internal ImmutableArray<IHookIntoDomainLoading> LoadingHooks { get; set; } = [];

    /// <summary>
    /// Whether the time of the world stands still in the next frame: while the world is hidden, and while it is paused
    /// and no loading screen shows.
    /// </summary>
    internal bool IsTimeStill => IsHidden || (IsPaused && !IsLoadingScreen);

    /// <summary>
    /// How fast the time of the world runs in the next frame.
    /// </summary>
    /// <remarks>
    /// While the loading screen shows, no domain is open, and time runs as it is, however the world that it replaces
    /// was set.
    /// </remarks>
    internal float FrameTimeScale =>
        (IsTimeStill, IsLoadingScreen) switch
        {
            (true, _) => 0,
            (_, true) => 1,
            _ => TimeScale,
        };

    // Whether a load hides what the world holds from the viewer, from when the gems hid it until they start to show
    // it. It is false outside a load. Any thread.
    private bool IsHidden
    {
        get => Volatile.Read(ref field);
        set => Volatile.Write(ref field, value);
    }

    private bool IsLoadingScreen => IsLoading && Domains.IsEmpty;

    private IEcs Ecs => _ecs ?? throw new InvalidOperationException($"No entity call works: {NoEcs}");

    /// <summary>
    /// Creates an entity with <paramref name="components"/> now.
    /// </summary>
    /// <remarks>
    /// An entity whose <see cref="Tags"/> hold <see cref="Tag.Global"/> outlives each domain that replaces the world.
    /// </remarks>
    public Entity Create(ReadOnlySpan<IComponent> components) => Ecs.Create(components);

    /// <inheritdoc/>
    public void CreateMany(ReadOnlySpan<ImmutableArray<IComponent>> entities, Span<Entity> created) =>
        Ecs.CreateMany(entities, created);

    /// <inheritdoc/>
    public void DestroyMany(ReadOnlySpan<Entity> entities) => Ecs.DestroyMany(entities);

    /// <summary>
    /// Returns the game as a save holds it: the open domains, and how the world differs from them.
    /// </summary>
    /// <remarks>
    /// It returns why not while the world loads or has no open domain, or when no gem provides the save serializer. A
    /// later run of the same gems can read the bytes.
    /// </remarks>
    public async Task<Result<byte[]>> SaveAsync(CancellationToken cancel)
    {
        long saveStart = _metrics.WorldLoadDurations.Start(_time);
        Task<Result<byte[]>> saving;
        using (await EnterTurnAsync(cancel).ConfigureAwait(false))
        {
            await _threads.Enter(EngineThread.Game);
            saving = StartSaveAsync();
        }

        Result<byte[]> bytes = await saving.ConfigureAwait(false);
        RecordPhase(saveStart, "save");

        return bytes;
    }

    /// <summary>
    /// Puts the world back as the <paramref name="bytes"/> of <see cref="SaveAsync(CancellationToken)"/> hold it, in
    /// place of everything in the world, globals too.
    /// </summary>
    /// <remarks>
    /// It returns why not when no gem provides the save serializer, the serializer refuses the bytes, or one of the
    /// domains does not open. Then the world stays as it was.
    /// </remarks>
    public async Task<Result> RestoreAsync(byte[] bytes, IProgress<LoadProgress>? progress, CancellationToken cancel)
    {
        if (_serializer is not { } serializer)
            return Result.Failure(NoSaveSerializer);

        long restoreStart = _metrics.WorldLoadDurations.Start(_time);

        // The read makes the script values of the save, which no entity holds until the world is in. It is in the
        // turn, so that no save and no flush frees them before that.
        using Subscription turn = await EnterTurnAsync(cancel).ConfigureAwait(false);
        Result<SaveData> read = serializer.Read(bytes);
        if (!read.Ok)
            return Result.Failure(read.Error);

        SaveData saved = read.Value;
        await _threads.Enter(EngineThread.Game);
        try
        {
            if (_ecs is null)
                return Result.Failure(NoEcs);

            ShowLoading(
                $"Loading a save of {string.Join(", ", saved.Domains.Select(GetName))}...",
                "Reading the domains...",
                progress
            );
            Task<ImmutableArray<ImmutableArray<IComponent>>> screen = ReadLoadingScreenAsync();
            Result<DomainRead>[] reads = await Task.WhenAll(
                    saved.Domains.Select(domain => ReadDomainAsync(domain, progress, cancel))
                )
                .ConfigureAwait(false);
            for (int i = 0; i < reads.Length; i++)
            {
                if (!reads[i].Ok)
                    return Result.Failure($"{GetName(saved.Domains[i])} did not open: {reads[i].Error}");
            }

            ImmutableArray<DomainRead> domains = [.. reads.Select(static domain => domain.Value)];
            ImmutableArray<(SpawnedPart Spawn, Prefab Prefab)> spawns = await ReadSpawnsAsync(saved.Changes, cancel)
                .ConfigureAwait(false);
            ImmutableArray<ImmutableArray<IComponent>> entities = await Task.Run(
                    () => saved.Changes.ApplyTo(GetPlacedByKey(domains, spawns)),
                    cancel
                )
                .ConfigureAwait(false);
            await ReplaceAsync(
                    entities,
                    await screen.ConfigureAwait(false),
                    isClearingGlobals: true,
                    domains,
                    (saved.Changes.IsPaused, saved.Changes.TimeScale),
                    progress,
                    cancel
                )
                .ConfigureAwait(false);
            _log.Info($"Put the world back: {entities.Length} entities in {domains.Length} domains.");

            return Result.Success();
        }
        finally
        {
            RecordPhase(restoreStart, "restore");
        }
    }

    /// <inheritdoc/>
    public void Destroy(Entity entity) => Ecs.Destroy(entity);

    /// <inheritdoc/>
    public bool IsAlive(Entity entity) => Ecs.IsAlive(entity);

    /// <inheritdoc/>
    public void Set<T>(Entity entity, in T component)
        where T : unmanaged, IComponent => Ecs.Set(entity, in component);

    /// <inheritdoc/>
    public void Set(Entity entity, ReadOnlySpan<IComponent> components) => Ecs.Set(entity, components);

    /// <inheritdoc/>
    public ref readonly T Get<T>(Entity entity)
        where T : unmanaged, IComponent => ref Ecs.Get<T>(entity);

    /// <inheritdoc/>
    public ref T Mutate<T>(Entity entity)
        where T : unmanaged, IComponent => ref Ecs.Mutate<T>(entity);

    /// <inheritdoc/>
    public bool Has<T>(Entity entity)
        where T : unmanaged, IComponent => Ecs.Has<T>(entity);

    /// <inheritdoc/>
    public void Remove<T>(Entity entity)
        where T : unmanaged, IComponent => Ecs.Remove<T>(entity);

    /// <inheritdoc/>
    public IComponent[] GetComponents(Entity entity) => Ecs.GetComponents(entity);

    /// <inheritdoc/>
    public EcsQuery<EcsChunk> Query() => Ecs.Query();

    /// <inheritdoc/>
    public EcsQuery<EcsChunk<T1>> Query<T1>()
        where T1 : unmanaged, IComponent => Ecs.Query<T1>();

    /// <inheritdoc/>
    public EcsQuery<EcsChunk<T1, T2>> Query<T1, T2>()
        where T1 : unmanaged, IComponent
        where T2 : unmanaged, IComponent => Ecs.Query<T1, T2>();

    /// <inheritdoc/>
    public EcsQuery<EcsMutableChunk<T1>> Mutate<T1>()
        where T1 : unmanaged, IComponent => Ecs.Mutate<T1>();

    /// <inheritdoc/>
    public EcsQuery<EcsMutableChunk<T1, T2>> Mutate<T1, T2>()
        where T1 : unmanaged, IComponent
        where T2 : unmanaged, IComponent => Ecs.Mutate<T1, T2>();

    /// <inheritdoc/>
    public void MutateParallel<TState, T1>(in TState state, EcsChunkRun<TState, EcsMutableChunk<T1>> run)
        where T1 : unmanaged, IComponent => Ecs.MutateParallel(in state, run);

    /// <inheritdoc/>
    public void MutateParallel<TState, T1, T2>(in TState state, EcsChunkRun<TState, EcsMutableChunk<T1, T2>> run)
        where T1 : unmanaged, IComponent
        where T2 : unmanaged, IComponent => Ecs.MutateParallel(in state, run);

    /// <summary>
    /// Opens <paramref name="domain"/> in place of what is in the world but the globals, with the player at its spawn.
    /// </summary>
    /// <remarks>
    /// The loading screen shows until the domain is there. It returns why not when the domain does not load or no gem
    /// gives the ECS. Then the world stays as it was.
    /// </remarks>
    public async Task<Result> OpenAsync(
        AssetHandle<Domain> domain,
        IProgress<LoadProgress>? progress,
        CancellationToken cancel
    )
    {
        using Subscription turn = await EnterTurnAsync(cancel).ConfigureAwait(false);
        await _threads.Enter(EngineThread.Game);
        if (_ecs is null)
            return Result.Failure(NoEcs);

        long openStart = _metrics.WorldLoadDurations.Start(_time);
        ShowLoading($"Loading {GetName(domain)}...", "Reading...", progress);

        // The loading screen and the player are read at the same time as the domain.
        Task<ImmutableArray<ImmutableArray<IComponent>>> screen = ReadLoadingScreenAsync();
        AssetHandle<Prefab> playerPrefab = _app.Project?.Player ?? AssetHandle<Prefab>.None;
        Task<Result<Prefab>> playerRead = _assets.LoadAsync(playerPrefab, progress, cancel);
        Result<DomainRead> read = await ReadDomainAsync(domain, progress, cancel).ConfigureAwait(false);
        Result<Prefab> playerLoaded = await playerRead.ConfigureAwait(false);
        ImmutableArray<ImmutableArray<IComponent>> loadingScreen = await screen.ConfigureAwait(false);
        if (!read.Ok)
            return Result.Failure(read.Error);

        DomainRead opened = read.Value;
        ImmutableArray<ImmutableArray<IComponent>> placed = GetEntities(opened);
        ImmutableArray<ImmutableArray<IComponent>> player =
            playerPrefab == AssetHandle<Prefab>.None ? [] : GetPlayer(domain, playerPrefab, placed, playerLoaded);
        await ReplaceAsync(
                [.. placed, .. player],
                loadingScreen,
                isClearingGlobals: false,
                [opened],
                time: null,
                progress,
                cancel
            )
            .ConfigureAwait(false);
        _log.Info($"Opened {GetName(domain)}: {placed.Length} entities.");
        RecordPhase(openStart, "open_domain");

        return Result.Success();
    }

    /// <summary>
    /// Loads <paramref name="prefab"/>, puts it in the world at <paramref name="at"/>, and returns its entities.
    /// </summary>
    /// <remarks>
    /// The caller destroys the entities. When a domain replaces the world, the entities that are still there go. When
    /// the file of the prefab changes, they take the change, but what the game changed in them stays. An entity whose
    /// scripts change with the file, or that loses a component, is made again as another entity. It returns why not
    /// when the prefab does not load or no gem gives the ECS. For a single entity, use <see cref="Create"/>.
    /// </remarks>
    public async Task<Result<ImmutableArray<Entity>>> SpawnAsync(
        AssetHandle<Prefab> prefab,
        Transform at,
        IProgress<LoadProgress>? progress,
        CancellationToken cancel
    )
    {
        if (_ecs is null)
            return Result.Failure(NoEcs);

        Result<Prefab> loaded = await _assets.LoadAsync(prefab, progress, cancel).ConfigureAwait(false);
        if (!loaded.Ok)
            return Result.Failure(loaded.Error);

        // The file can change while the spawn waits for its turn, and only what is in the world then follows it.
        using Subscription turn = await EnterTurnAsync(cancel).ConfigureAwait(false);
        loaded = await _assets.LoadAsync(prefab, null, cancel).ConfigureAwait(false);
        if (!loaded.Ok)
            return Result.Failure(loaded.Error);

        ImmutableArray<ImmutableArray<IComponent>> coming = AddSpawn(prefab, loaded.Value, at);
        await _threads.Enter(EngineThread.Game);

        return Result.Success(CreateEntities(coming));
    }

    /// <summary>
    /// The part that placed each entity of the open domains, as the files of its domain hold it and where they place
    /// it, by the <see cref="Owner"/> of the entity.
    /// </summary>
    /// <remarks>
    /// Call it on the game thread. The entity itself can have moved or changed since its domain opened.
    /// </remarks>
    public Dictionary<Owner, PlacedPart> GetPlaced() =>
        _read.Values.SelectMany(GetPlaced).ToDictionary(static placed => placed.Owner, static placed => placed.Part);

    /// <summary>
    /// Frees the script values that no entity holds.
    /// </summary>
    /// <remarks>
    /// Call it from any thread. It waits for a load or a save that runs, because no entity holds yet what a load
    /// brings.
    /// </remarks>
    internal async Task FlushAsync(CancellationToken cancel)
    {
        using Subscription turn = await EnterTurnAsync(cancel).ConfigureAwait(false);
        await _threads.Enter(EngineThread.Game);
        FreeKeptScriptState();
    }

    /// <summary>
    /// Copies the world on the game thread, then compares it and writes the save on a worker.
    /// </summary>
    /// <remarks>
    /// Call it on the game thread. The next save frees the script state that the copy refers to only after this write
    /// ends.
    /// </remarks>
    internal Task<Result<byte[]>> StartSaveAsync()
    {
        if (IsLoading || Domains.IsEmpty)
        {
            return Task.FromResult<Result<byte[]>>(
                Result.Failure(IsLoading ? "the world is loading." : "no domain is open.")
            );
        }

        if (_serializer is not { } serializer)
            return Task.FromResult<Result<byte[]>>(Result.Failure(NoSaveSerializer));

        RunSaveHooks();
        FreeKeptScriptState();

        ImmutableArray<AssetHandle<Domain>> open = Domains;
        ImmutableArray<DomainRead> domains = [.. open.Select(domain => _read[domain])];

        // A copy of each entity's components: the placed and the spawned by their keys, the others as made.
        HashSet<SpawnedPart> spawned = [];
        Dictionary<string, IReadOnlyDictionary<string, IComponent>> placed = [];
        ImmutableArray<IReadOnlyDictionary<string, IComponent>>.Builder made = ImmutableArray.CreateBuilder<
            IReadOnlyDictionary<string, IComponent>
        >();
        foreach (Entity entity in ListEntities())
        {
            IReadOnlyDictionary<string, IComponent> components = ToByType(GetComponents(entity));
            if (Has<Owner>(entity))
                placed[GetKey(Get<Owner>(entity))] = components;
            // The game can make a copy of a spawned entity, with its components. It is no part of the spawn, and it can
            // outlive the spawn and its prefab.
            else if (
                Has<SpawnedPart>(entity)
                && _spawnedFrom.ContainsKey(Get<SpawnedPart>(entity).Prefab)
                && placed.TryAdd(GetKey(Get<SpawnedPart>(entity)), components)
            )
                spawned.Add(Get<SpawnedPart>(entity) with { Index = 0 });
            else
                made.Add(components);
        }

        ImmutableArray<(SpawnedPart Spawn, Prefab Prefab)> spawns =
        [
            .. spawned.Select(spawn => (spawn, _spawnedFrom[spawn.Prefab])),
        ];
        ImmutableArray<IReadOnlyDictionary<string, IComponent>> unowned = made.ToImmutable();
        bool isPaused = IsPaused;
        float timeScale = TimeScale;
        Task<Result<byte[]>> saving = Task.Run(() =>
        {
            Dictionary<string, IReadOnlyDictionary<string, IComponent>> files = GetPlacedByKey(domains, []);
            foreach ((string key, IReadOnlyDictionary<string, IComponent> components) in GetPlacedByKey([], spawns))
            {
                // Without its SpawnedPart, so that the save holds the part of each: no file says what the game spawned.
                files.Add(key, ToByType(components.Values.Where(static component => component is not SpawnedPart)));
            }

            WorldChanges changes = WorldChanges.Compare(files, placed) with
            {
                Made = unowned,
                IsPaused = isPaused,
                TimeScale = timeScale,
            };

            return serializer.Write(new SaveData(open, changes));
        });
        // A second save can start before the first one ends, and the guards wait for both.
        _saving = Task.WhenAll(_saving, saving);

        return saving;
    }

    /// <summary>
    /// Changes the world for the assets read again, frees the material sets that no renderer holds, and lets a waiting
    /// replace continue.
    /// </summary>
    /// <remarks>
    /// Call it on the game thread when each frame starts, before the hooks of the gems.
    /// </remarks>
    internal void Pump()
    {
        // Give a prefab or a domain whose file changed to the entities that it made. Its load waits for the new asset.
        HashSet<ulong>? changed = null;
        foreach (AssetChanged asset in _events.GetTaken<AssetChanged>())
        {
            if (asset.Type == typeof(Prefab) || asset.Type == typeof(Domain))
                (changed ??= []).Add(asset.Id);
        }

        if (changed is not null)
            ReopenAsync(changed, _app.Lifetime).FireAndForget(_log);

        // A save that still writes on a worker reads the sets, so none is freed until it ends.
        if (_ecs is { } ecs && _saving.IsCompleted)
            MaterialSets.SweepIfDue(ecs);

        // Let a replace waiting for this frame go on.
        _frame++;
        TaskCompletionSource starting = _frameStarting;
        _frameStarting = new TaskCompletionSource();
        starting.SetResult();
    }

    /// <summary>
    /// Puts back the world that the last run saved, or else opens the entry point, as <see cref="Started"/>.
    /// </summary>
    /// <remarks>
    /// The entry point is that of the project, or the default when the project names none or its own does not open.
    /// </remarks>
    internal void Start(IProgress<LoadProgress>? progress, CancellationToken cancel)
    {
        Task<Result<byte[]>>? saved = _saved.Bytes;
        _saved.Bytes = null;
        Started = StartAsync(saved?.WaitAsync(cancel), progress, cancel);
        Started.FireAndForget(_log);
    }

    /// <summary>
    /// Saves the world for the next run, which starts from it.
    /// </summary>
    internal void SaveForNextRun() => _saved.Bytes = StartSaveAsync();

    // The entities that the files of the domains and of the spawned prefabs make, by their keys.
    private static Dictionary<string, IReadOnlyDictionary<string, IComponent>> GetPlacedByKey(
        ImmutableArray<DomainRead> domains,
        ImmutableArray<(SpawnedPart Spawn, Prefab Prefab)> spawns
    )
    {
        ImmutableArray<IComponent>[] entities =
        [
            .. domains.SelectMany(domain => GetEntities(domain)),
            .. spawns.SelectMany(static spawned => GetEntities(spawned.Prefab, spawned.Spawn)),
        ];
        KeyValuePair<string, IReadOnlyDictionary<string, IComponent>>[] placed = new KeyValuePair<
            string,
            IReadOnlyDictionary<string, IComponent>
        >[entities.Length];

        // GetEntities puts the owner or the spawned part of each entity last.
        Parallel.For(0, entities.Length, i => placed[i] = new(GetKey(entities[i][^1]), ToByType(entities[i])));

        return [with(placed)];
    }

    private static Dictionary<string, IComponent> ToByType(IEnumerable<IComponent> components) =>
        components.ToDictionary(component => component.GetType().Name);

    // The key of a placed or a spawned entity by its Owner or its SpawnedPart, the same in each run.
    private static string GetKey(IComponent source) =>
        source is SpawnedPart part ? GetKey(part) : GetKey((Owner)source);

    private static string GetKey(Owner owner) => $"{owner.Domain.Id}/{owner.Prefab.Id}/{owner.Index}";

    private static string GetKey(SpawnedPart part) => $"spawn/{part.Spawn}/{part.Index}";

    // Each part of the prefab put at the transform at, with its transform in the world: a part before the parts under
    // it. It is the order in which the world spawns the parts, so a part's place in the list is the Owner.Index of the
    // entity that it spawns as.
    private static ImmutableArray<PlacedPart> PlaceParts(Prefab prefab, Transform at)
    {
        ImmutableArray<PlacedPart>.Builder placed = ImmutableArray.CreateBuilder<PlacedPart>();
        AddPlaced(prefab.Parts, at, placed);

        return placed.ToImmutable();
    }

    private static void AddPlaced(
        ImmutableArray<PrefabPart> parts,
        Transform parent,
        ImmutableArray<PlacedPart>.Builder placed
    )
    {
        foreach (PrefabPart part in parts)
        {
            // The part's transform under its parent's, or its parent's place when the part has none.
            Transform? own = part.Components.OfType<Transform>().Cast<Transform?>().FirstOrDefault();
            Transform at = own is { } local ? local.Under(parent) : parent;
            placed.Add(new PlacedPart(part, at));
            AddPlaced(part.Children, at, placed);
        }
    }

    // One entity for each part of the prefab of the spawn, as PlaceParts orders and places them, each with its part.
    private static ImmutableArray<ImmutableArray<IComponent>> GetEntities(Prefab prefab, SpawnedPart spawn) =>
        [.. PlaceParts(prefab, spawn.At).Select((part, index) => ToComponents(part).Add(spawn with { Index = index }))];

    // Whether an entity with the components now can take the components coming and stay the same entity. Only a new
    // entity starts its scripts over, and Set takes no component off.
    private static bool CanTake(IReadOnlyDictionary<string, IComponent> now, Dictionary<string, IComponent> coming) =>
        now.Keys.All(coming.ContainsKey)
        && (
            !now.TryGetValue(nameof(ScriptContainer), out IComponent? scripts)
            || scripts.Equals(coming[nameof(ScriptContainer)])
        );

    // The components of the entity of a placed part: those of the part, with its transform where it is placed.
    private static ImmutableArray<IComponent> ToComponents(PlacedPart placed) =>
        ImmutableArray.CreateRange(
            placed.Part.Components,
            static (component, at) => component is Transform ? at : component,
            placed.At
        );

    // Where the domain places each of its prefabs: its globals first, then its chunks.
    private static ImmutableArray<(AssetHandle<Prefab> Prefab, Transform At)> GetPlaces(Domain domain) =>
        [
            .. domain.Globals.Select(static global => (global, new Transform())),
            .. domain.Chunks.Select(chunk =>
                (chunk.Prefab, new Transform { Position = new Vector3(chunk.X, chunk.Y, chunk.Z) * domain.ChunkSize })
            ),
        ];

    // The entities of the prefabs of the domain, each with its owner.
    private static ImmutableArray<ImmutableArray<IComponent>> GetEntities(DomainRead domain) =>
        [.. GetPlaced(domain).Select(static placed => ToComponents(placed.Part).Add(placed.Owner))];

    // Each part that the domain places, with the owner of its entity. The index of an owner counts the parts of one
    // prefab through each place of it, so a prefab that the domain places two times gives each part its own owner.
    private static IEnumerable<(Owner Owner, PlacedPart Part)> GetPlaced(DomainRead domain)
    {
        Dictionary<AssetHandle<Prefab>, int> counts = [];
        foreach (PlacedPrefab prefab in domain.Prefabs)
        {
            foreach (PlacedPart part in PlaceParts(prefab.Prefab, prefab.At))
            {
                int index = counts.GetValueOrDefault(prefab.Handle);
                counts[prefab.Handle] = index + 1;

                yield return (
                    new Owner
                    {
                        Domain = domain.Handle,
                        Prefab = prefab.Handle,
                        Index = index,
                    },
                    part
                );
            }
        }
    }

    // A new spawn of the prefab at the transform at: its entities, each with its SpawnedPart. Hold the turn. When
    // entities of the prefab are in the world already, it is made as they are: if loaded is newer, the change of its
    // file has yet to reach them, and it reaches this spawn with them.
    private ImmutableArray<ImmutableArray<IComponent>> AddSpawn(
        AssetHandle<Prefab> prefab,
        Prefab loaded,
        Transform at
    ) =>
        GetEntities(
            _spawnedFrom.GetOrAdd(prefab, loaded),
            new SpawnedPart
            {
                Prefab = prefab,
                At = at,
                Spawn = ++_lastSpawn,
            }
        );

    // Lets go of each prefab that no entity of the world was spawned from. Game thread.
    private void DropUnusedSpawnedFrom()
    {
        HashSet<AssetHandle<Prefab>> used = [];
        foreach (EcsChunk<SpawnedPart> chunk in Query<SpawnedPart>())
        {
            foreach (ref readonly SpawnedPart part in chunk.First)
            {
                used.Add(part.Prefab);
            }
        }

        foreach (AssetHandle<Prefab> prefab in _spawnedFrom.Keys.Except(used))
        {
            _spawnedFrom.TryRemove(prefab, out _);
        }
    }

    // The spawns whose entities the changes hold, each with its prefab. A prefab that does not load is an error, and
    // its spawns are left out. Hold the turn.
    private async Task<ImmutableArray<(SpawnedPart Spawn, Prefab Prefab)>> ReadSpawnsAsync(
        WorldChanges changes,
        CancellationToken cancel
    )
    {
        HashSet<SpawnedPart> spawns = [];
        foreach (EntityChange change in changes.Changed.Values)
        {
            if (change.Set.TryGetValue(nameof(SpawnedPart), out IComponent? part))
                spawns.Add((SpawnedPart)part with { Index = 0 });
        }

        ImmutableArray<(SpawnedPart Spawn, Prefab Prefab)>.Builder read = ImmutableArray.CreateBuilder<(
            SpawnedPart Spawn,
            Prefab Prefab
        )>(spawns.Count);
        foreach (IGrouping<AssetHandle<Prefab>, SpawnedPart> spawned in spawns.GroupBy(static spawn => spawn.Prefab))
        {
            Result<Prefab> loaded = await _assets.LoadAsync(spawned.Key, null, cancel).ConfigureAwait(false);
            if (!loaded.Ok)
            {
                _log.Error($"The save goes without the entities of a spawned prefab: {loaded.Error}");

                continue;
            }

            Prefab prefab = _spawnedFrom.GetOrAdd(spawned.Key, loaded.Value);
            foreach (SpawnedPart spawn in spawned)
            {
                _lastSpawn = Math.Max(_lastSpawn, spawn.Spawn);
                read.Add((spawn, prefab));
            }
        }

        return read.ToImmutable();
    }

    private void RecordPhase(long start, string phase) =>
        _metrics.WorldLoadDurations.RecordSince(
            start,
            _time,
            new KeyValuePair<string, object?>(Metrics.PhaseTag, phase)
        );

    // Records the time since start as phase, and starts the next phase.
    private void MarkPhase(ref long start, string phase)
    {
        RecordPhase(start, phase);
        start = _metrics.WorldLoadDurations.Start(_time);
    }

    private async Task StartAsync(
        Task<Result<byte[]>>? restorePoint,
        IProgress<LoadProgress>? progress,
        CancellationToken cancel
    )
    {
        if (restorePoint is not null)
        {
            Result<byte[]> saved = await restorePoint.ConfigureAwait(false);
            Result restored = saved.Ok
                ? await RestoreAsync(saved.Value, progress, cancel).ConfigureAwait(false)
                : saved;
            if (restored.Ok)
                return;

            if (saved.Ok)
                _log.Error($"The world goes back to the entry point: its save did not open: {restored.Error}");
            else
                _log.Warn($"The world goes back to the entry point: it was not saved: {saved.Error}");
        }

        if (_ecs is null)
        {
            _log.Warn($"No domain was opened: {NoEcs}");

            return;
        }

        AssetHandle<Domain> fallback = _assets.GetDefault<Domain>();
        AssetHandle<Domain> entry = _app.Project?.EntryPoint ?? AssetHandle<Domain>.None;
        AssetHandle<Domain> first = entry == AssetHandle<Domain>.None ? fallback : entry;
        Result opened = await OpenAsync(first, progress, cancel).ConfigureAwait(false);
        if (opened.Ok)
            return;

        _log.Error($"{GetName(first)} did not open: {opened.Error}");
        if (first == fallback)
            return;

        Result second = await OpenAsync(fallback, progress, cancel).ConfigureAwait(false);
        if (!second.Ok)
            _log.Error($"The default domain did not open either: {second.Error}");
    }

    // Waits until no other work on the world runs. The caller then enters the game thread itself, as the await of
    // this task can continue on any thread. The end of the subscription hides the loading screen and lets the next
    // work in.
    private async Task<Subscription> EnterTurnAsync(CancellationToken cancel)
    {
        await _turn.WaitAsync(cancel).ConfigureAwait(false);

        return new Subscription(() =>
        {
            _loading = null;
            _turn.Release();
        });
    }

    // A copy of the list of every entity, in the order of the chunks.
    private List<Entity> ListEntities()
    {
        List<Entity> entities = [];
        foreach (EcsChunk chunk in Query())
        {
            entities.AddRange(chunk.Entities);
        }

        return entities;
    }

    private ImmutableArray<Entity> CreateEntities(ImmutableArray<ImmutableArray<IComponent>> entities)
    {
        Entity[] created = new Entity[entities.Length];
        Ecs.CreateMany(entities.AsSpan(), created);

        return ImmutableCollectionsMarshal.AsImmutableArray(created);
    }

    // Frees the script values that no entity holds. A save that still writes reads them, so the next call frees them.
    private void FreeKeptScriptState()
    {
        if (!_saving.IsCompleted)
            return;

        HashSet<ScriptValues> held = [];
        foreach (EcsChunk<ScriptContainer> chunk in Query<ScriptContainer>())
        {
            foreach (ref readonly ScriptContainer scripts in chunk.First)
            {
                AddValues(in scripts, held);
            }
        }

        ScriptValueSets.FreeUnheld(held);

        static void AddValues(in ScriptContainer scripts, HashSet<ScriptValues> held)
        {
            foreach (ScriptSlot slot in scripts)
            {
                held.Add(slot.Values);
            }
        }
    }

    private void RunSaveHooks()
    {
        foreach (IHookIntoWorldSave hook in SaveHooks)
        {
            hook.OnWorldSaving();
        }
    }

    private string GetName(AssetHandle<Domain> domain) => _assets.GetPath(domain) ?? "a domain";

    // Puts what arrives in place of the world through the loading screen, and shows nothing half ready or left over.
    private async Task ReplaceAsync(
        ImmutableArray<ImmutableArray<IComponent>> arriving,
        ImmutableArray<ImmutableArray<IComponent>> screen,
        bool isClearingGlobals,
        ImmutableArray<DomainRead> domains,
        (bool IsPaused, float TimeScale)? time,
        IProgress<LoadProgress>? progress,
        CancellationToken cancel
    )
    {
        IsLoading = true;
        long replaceStart = _metrics.WorldLoadDurations.Start(_time);
        long phaseStart = replaceStart;
        try
        {
            // The gems start to load what comes now, so that it loads while the fades and the loading screen show.
            await _threads.Enter(EngineThread.Game);
            Task starting = RunHooksAsync(hooks => hooks.OnDomainReadAsync(arriving, cancel), "starting its loads");
            MarkPhase(ref phaseStart, "start_loads");

            // A world that shows is hidden first, so that the loading screen takes its place unseen. An empty world
            // shows nothing, so the loading screen takes its place at once.
            bool wasShowing = false;
            foreach (EcsChunk chunk in Query())
            {
                wasShowing |= chunk.Entities.Length > 0;
            }

            if (wasShowing)
                await HideAsync(false, cancel).ConfigureAwait(false);

            MarkPhase(ref phaseStart, "fade_out_world");

            // Everything in the world leaves but its globals, those too with isClearingGlobals. A global that stays
            // outlives the domain that owned it, so it is owned by none, as an entity made as the game runs.
            await _threads.Enter(EngineThread.Game);
            List<Entity> leaving = [];
            List<Entity> staying = [];
            foreach (Entity entity in ListEntities())
            {
                bool isGlobal = Has<Tags>(entity) && Get<Tags>(entity).Has(Tag.Global);
                if (isClearingGlobals || !isGlobal)
                    leaving.Add(entity);
                else
                    staying.Add(entity);
            }

            Ecs.DestroyMany(CollectionsMarshal.AsSpan(leaving));
            foreach (Entity entity in staying)
            {
                Remove<Owner>(entity);
            }

            _read.Clear();
            Domains = [];

            // In the same turn as the destroy, so no frame shows an empty world while the gems clean up.
            ImmutableArray<Entity> loading = CreateEntities(screen);
            await RunHooksAsync(hooks => hooks.OnDomainUnloadedAsync(cancel), "cleaning up").ConfigureAwait(false);
            MarkPhase(ref phaseStart, "clear_world");

            // The loading screen shows. Its time stood still while it was hidden. Nothing waits for it to settle.
            await _threads.Enter(EngineThread.Game);
            if (wasShowing)
                await ShowAsync(cancel).ConfigureAwait(false);

            MarkPhase(ref phaseStart, "fade_to_loading_screen");
            await starting.ConfigureAwait(false);
            await _threads.Enter(EngineThread.Game);
            ShowLoadingStep($"Preparing {arriving.Length} entities...", progress);
            await RunHooksAsync(hooks => hooks.OnDomainLoadingAsync(arriving, cancel), "preparing")
                .ConfigureAwait(false);
            MarkPhase(ref phaseStart, "on_domain_loading");

            // A gem that doesn't hook into domain loading may still be loading what comes.
            ShowLoadingStep("Waiting for the assets in load...", progress);
            while (_assets.HasLoadsInFlight)
            {
                await _frameStarting.Task.WaitAsync(cancel).ConfigureAwait(false);
                await _threads.Enter(EngineThread.Game);
            }

            MarkPhase(ref phaseStart, "loads_in_flight_wait");
            // What arrives settles hidden. A loading screen that took the place of an empty world goes at once.
            await HideAsync(!wasShowing, cancel).ConfigureAwait(false);
            MarkPhase(ref phaseStart, "fade_out_loading_screen");

            await _threads.Enter(EngineThread.Game);
            Ecs.DestroyMany(loading.AsSpan());
            await RunHooksAsync(hooks => hooks.OnDomainUnloadedAsync(cancel), "cleaning up").ConfigureAwait(false);

            MarkPhase(ref phaseStart, "unload_loading_screen");
            // What arrives: the domains as they were read, their entities, and the time of a save.
            await _threads.Enter(EngineThread.Game);
            foreach (DomainRead domain in domains)
            {
                _read[domain.Handle] = domain;
                Domains = Domains.Add(domain.Handle);
            }

            CreateEntities(arriving);
            DropUnusedSpawnedFrom();
            if (time is { } saved)
            {
                IsPaused = saved.IsPaused;
                TimeScale = saved.TimeScale;
            }

            MarkPhase(ref phaseStart, "arrive");

            // The world that came holds the sets of script state that its copies take up, so the sweep waits for it:
            // what the old world held is held by nothing now.
            FreeKeptScriptState();

            ShowLoadingStep("Settling...", progress);
            await SettleAsync(cancel).ConfigureAwait(false);
            MarkPhase(ref phaseStart, "settle");

            // The low-latency GC Program asks for seldom collects gen 2, so what the load, the unloads and the gems'
            // first copies of the arrived world threw away would stay committed: one collection that compacts and
            // decommits gives it back, while the world is still hidden.
            await _threads.Enter(EngineThread.Game);
            GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            MarkPhase(ref phaseStart, "gc");

            _loading = null;
            await ShowAsync(cancel).ConfigureAwait(false);
            MarkPhase(ref phaseStart, "fade_in");
            RecordPhase(replaceStart, "replace");
        }
        finally
        {
            IsLoading = false;
            IsHidden = false;
        }
    }

    // The gems hide what the world holds, such as behind a cover. From then on its time stands still.
    private async Task HideAsync(bool isAtOnce, CancellationToken cancel)
    {
        await RunHooksAsync(hooks => hooks.OnWorldHidingAsync(isAtOnce, cancel), "hiding the world")
            .ConfigureAwait(false);
        IsHidden = true;
    }

    // The gems show what the world holds now. Its time runs from the start, so that nothing shows frozen.
    private async Task ShowAsync(CancellationToken cancel)
    {
        IsHidden = false;
        await RunHooksAsync(hooks => hooks.OnWorldShowingAsync(cancel), "showing the world").ConfigureAwait(false);
    }

    // Waits for the gems to settle what arrived, up to the settle limits. At the limit, it cancels their hooks.
    private async Task SettleAsync(CancellationToken cancel)
    {
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        Task settled = RunHooksAsync(hooks => hooks.OnDomainArrivedAsync(limit.Token), "settling");
        long start = _time.GetTimestamp();
        uint lastFrame = _frame + (uint)SettleLimitFrames;
        while (
            !settled.IsCompleted && (_time.GetElapsedTime(start).TotalSeconds < SettleLimitSec || _frame < lastFrame)
        )
        {
            await Task.WhenAny(settled, _frameStarting.Task).WaitAsync(cancel).ConfigureAwait(false);
            await _threads.Enter(EngineThread.Game);
        }

        await limit.CancelAsync().ConfigureAwait(false);
        try
        {
            await settled.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
            _log.Warn(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"The gems did not settle in {SettleLimitSec} s and {SettleLimitFrames} frames, so the world shows as it is."
                )
            );
        }
    }

    // Shows a load and its first step on the loading screen, in the log and to what follows the load's progress.
    private void ShowLoading(string loading, string step, IProgress<LoadProgress>? progress)
    {
        _log.Info(loading);
        _loading = new LoadingText(loading, string.Empty);
        ShowLoadingStep(step, progress);
    }

    private void ShowLoadingStep(string step, IProgress<LoadProgress>? progress)
    {
        _log.Info(step);
        if (_loading is not { } loading)
            return;

        _loading = loading with { Step = step };
        progress?.Report(new LoadProgress($"{loading.What} {step}", 0, 0));
    }

    // Runs the hook on each gem at the same time. A hook that fails is logged, and the replace continues without it.
    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "Whatever a gem's hook throws, it is logged and the replace goes on; the other gems' hooks still run."
    )]
    private async Task RunHooksAsync(Func<IHookIntoDomainLoading, Task> hook, string doing)
    {
        await Task.WhenAll(LoadingHooks.Select(RunOneAsync)).ConfigureAwait(false);

        async Task RunOneAsync(IHookIntoDomainLoading gem)
        {
            try
            {
                await hook(gem).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _log.Error(
                    $"{GemName.Get(gem.GetType())} failed {doing} as the world changed, and it goes on without it: {ex}"
                );
            }
        }
    }

    // Gives the changed assets to the entities that were spawned from one, and opens again each open domain that is or
    // places one.
    private async Task ReopenAsync(HashSet<ulong> changed, CancellationToken cancel)
    {
        using Subscription turn = await EnterTurnAsync(cancel).ConfigureAwait(false);
        await _threads.Enter(EngineThread.Game);
        if (_ecs is null)
            return;

        DropUnusedSpawnedFrom();
        foreach (AssetHandle<Prefab> prefab in _spawnedFrom.Keys.Where(prefab => changed.Contains(prefab.Id)))
        {
            await FollowAsync(prefab, cancel).ConfigureAwait(false);
        }

        await _threads.Enter(EngineThread.Game);
        foreach (AssetHandle<Domain> open in Domains)
        {
            bool isChanged =
                changed.Contains(open.Id)
                || GetPlaces(_read[open].Domain).Any(place => changed.Contains(place.Prefab.Id));
            if (isChanged)
                await ReopenAsync(open, cancel).ConfigureAwait(false);
        }
    }

    // Makes the entities of the domain again from its files. A field that the game changed keeps that change.
    private async Task ReopenAsync(AssetHandle<Domain> domain, CancellationToken cancel)
    {
        Result<DomainRead> read = await ReadDomainAsync(domain, null, cancel).ConfigureAwait(false);
        if (!read.Ok)
        {
            await _threads.Enter(EngineThread.Game);
            _log.Error($"{GetName(domain)} was not opened again: {read.Error}");

            return;
        }

        // What the files make, on a worker. Nothing of the game's entities is read here, as frames run while it works.
        DomainRead was = _read[domain];
        (
            Dictionary<string, IReadOnlyDictionary<string, IComponent>> wasPlaced,
            Dictionary<string, IReadOnlyDictionary<string, IComponent>> filePlaced
        ) = await Task.Run(() => (GetPlacedByKey([was], []), GetPlacedByKey([read.Value], [])), cancel)
            .ConfigureAwait(false);

        // From here to the end there is no wait, so no frame runs between what is read of the entities and the change
        // of them: a change of the game is in the copy, and an entity that the game destroyed stays destroyed.
        await _threads.Enter(EngineThread.Game);

        // What the gems hold of the entities goes into their components first, so the entities that come again take up
        // the state of now and not that of the last save.
        RunSaveHooks();

        // The domain's entities as they are, by their keys.
        List<Entity> leaving = [];
        Dictionary<string, IReadOnlyDictionary<string, IComponent>> now = [];
        foreach (EcsChunk<Owner> chunk in Query<Owner>())
        {
            AddOwned(chunk, domain, leaving);
        }

        foreach (Entity entity in leaving)
        {
            now[GetKey(Get<Owner>(entity))] = ToByType(GetComponents(entity));
        }

        ImmutableArray<ImmutableArray<IComponent>> kept = WorldChanges
            .Compare(wasPlaced, now)
            .TakeFrom(wasPlaced, filePlaced, _json, ScriptValueSets)
            .ApplyTo(filePlaced);
        Ecs.DestroyMany(CollectionsMarshal.AsSpan(leaving));
        ImmutableArray<Entity> made = CreateEntities(kept);
        _read[domain] = read.Value;
        _log.Info($"Opened {GetName(domain)} again: {made.Length} entities, with what changed in them kept.");

        static void AddOwned(EcsChunk<Owner> chunk, AssetHandle<Domain> domain, List<Entity> owned)
        {
            for (int i = 0; i < chunk.Entities.Length; i++)
            {
                if (chunk.First[i].Domain == domain)
                    owned.Add(chunk.Entities[i]);
            }
        }
    }

    // Gives the entities that were spawned from the prefab what changed in its file. A field that the game changed keeps
    // that change.
    private async Task FollowAsync(AssetHandle<Prefab> prefab, CancellationToken cancel)
    {
        // A file that does not read again gives the prefab that loaded before, and the assets log why.
        Result<Prefab> read = await _assets.LoadAsync(prefab, null, cancel).ConfigureAwait(false);
        await _threads.Enter(EngineThread.Game);
        if (!read.Ok)
        {
            _log.Error($"The entities spawned from {_assets.GetPath(prefab)} stay as they are: {read.Error}");

            return;
        }

        Prefab was = _spawnedFrom[prefab];
        if (ReferenceEquals(read.Value, was))
            return;

        HashSet<SpawnedPart> spawns =
        [
            .. ListSpawned(prefab).Select(entity => Get<SpawnedPart>(entity) with { Index = 0 }),
        ];

        // What the files make, on a worker, as when a domain opens again.
        (
            Dictionary<string, IReadOnlyDictionary<string, IComponent>> wasMade,
            Dictionary<string, IReadOnlyDictionary<string, IComponent>> fileMakes
        ) = await Task.Run(
                () =>
                    (
                        GetPlacedByKey([], [.. spawns.Select(spawn => (spawn, was))]),
                        GetPlacedByKey([], [.. spawns.Select(spawn => (spawn, read.Value))])
                    ),
                cancel
            )
            .ConfigureAwait(false);

        // From here to the end there is no wait, as when a domain opens again.
        await _threads.Enter(EngineThread.Game);
        RunSaveHooks();
        Dictionary<string, Entity> entities = [];
        Dictionary<string, IReadOnlyDictionary<string, IComponent>> now = [];
        foreach (Entity entity in ListSpawned(prefab))
        {
            // A copy that the game made of a spawned entity is no part of the spawn, so it stays as it is.
            string key = GetKey(Get<SpawnedPart>(entity));
            if (entities.TryAdd(key, entity))
                now[key] = ToByType(GetComponents(entity));
        }

        // The game can hold the entities that its spawn returned, so each stays the same entity where it can.
        List<ImmutableArray<IComponent>> coming = [];
        foreach (
            ImmutableArray<IComponent> components in WorldChanges
                .Compare(wasMade, now)
                .TakeFrom(wasMade, fileMakes, _json, ScriptValueSets)
                .ApplyTo(fileMakes)
        )
        {
            Dictionary<string, IComponent> byType = ToByType(components);
            string key = GetKey(byType[nameof(SpawnedPart)]);
            if (now.TryGetValue(key, out IReadOnlyDictionary<string, IComponent>? held) && CanTake(held, byType))
            {
                Ecs.Set(entities[key], components.AsSpan());
                entities.Remove(key);
            }
            else
                coming.Add(components);
        }

        Ecs.DestroyMany([.. entities.Values]);
        CreateEntities([.. coming]);
        _spawnedFrom[prefab] = read.Value;
        _log.Info($"The {now.Count} spawned entities follow the change of {_assets.GetPath(prefab)}.");
    }

    // Each entity that was spawned from the prefab.
    private List<Entity> ListSpawned(AssetHandle<Prefab> prefab)
    {
        List<Entity> spawned = [];
        foreach (EcsChunk<SpawnedPart> chunk in Query<SpawnedPart>())
        {
            for (int i = 0; i < chunk.Entities.Length; i++)
            {
                if (chunk.First[i].Prefab == prefab)
                    spawned.Add(chunk.Entities[i]);
            }
        }

        return spawned;
    }

    // The entities of the loading screen of the project.
    private async Task<ImmutableArray<ImmutableArray<IComponent>>> ReadLoadingScreenAsync()
    {
        AssetHandle<Domain> screen = _app.Project?.LoadingScreen ?? AssetHandle<Domain>.None;
        if (screen == AssetHandle<Domain>.None)
            return [];

        Result<DomainRead> read = await ReadDomainAsync(screen, null, _app.Lifetime).ConfigureAwait(false);
        if (read.Ok)
            return GetEntities(read.Value);

        _log.Warn($"The loading screen was not shown: {read.Error}");

        return [];
    }

    // Loads the domain and the prefabs that it places. A prefab that does not load is an error, and is left out.
    private async Task<Result<DomainRead>> ReadDomainAsync(
        AssetHandle<Domain> handle,
        IProgress<LoadProgress>? progress,
        CancellationToken cancel
    )
    {
        long start = _metrics.WorldLoadDurations.Start(_time);
        try
        {
            Result<Domain> domain = await _assets.LoadAsync(handle, progress, cancel).ConfigureAwait(false);
            if (!domain.Ok)
                return Result.Failure(domain.Error);

            ImmutableArray<(AssetHandle<Prefab> Prefab, Transform At)> places = GetPlaces(domain.Value);
            if (places.Length > 0 && !_assets.CanImport<Prefab>())
                return Result.Failure(
                    $"{GetName(handle)} holds prefabs, and no gem that the project lists reads them."
                );

            // The prefabs of the places, loaded at once, telling how far that is, at the same indexes.
            const string Work = "Reading prefabs";
            int done = 0;
            progress?.Report(new LoadProgress(Work, 0, places.Length));
            Task<Result<Prefab>>[] loading = new Task<Result<Prefab>>[places.Length];
            for (int i = 0; i < loading.Length; i++)
            {
                loading[i] = LoadOneAsync(places[i].Prefab);
            }

            Result<Prefab>[] prefabs = await Task.WhenAll(loading).ConfigureAwait(false);
            ImmutableArray<PlacedPrefab>.Builder read = ImmutableArray.CreateBuilder<PlacedPrefab>(places.Length);
            for (int i = 0; i < places.Length; i++)
            {
                if (prefabs[i] is { Ok: true, Value: { } prefab })
                    read.Add(new PlacedPrefab(places[i].Prefab, places[i].At, prefab));
                else
                    _log.Error($"{GetName(handle)} goes without a prefab: {prefabs[i].Error}");
            }

            return Result.Success(new DomainRead(handle, domain.Value, read.ToImmutable()));

            async Task<Result<Prefab>> LoadOneAsync(AssetHandle<Prefab> prefab)
            {
                Result<Prefab> one = await _assets.LoadAsync(prefab, null, cancel).ConfigureAwait(false);
                progress?.Report(new LoadProgress(Work, Interlocked.Increment(ref done), places.Length));

                return one;
            }
        }
        finally
        {
            RecordPhase(start, "domain_read");
        }
    }

    // The entities of the player, a spawn. No domain owns them, so they stay when the domain opens again.
    private ImmutableArray<ImmutableArray<IComponent>> GetPlayer(
        AssetHandle<Domain> domain,
        AssetHandle<Prefab> prefab,
        ImmutableArray<ImmutableArray<IComponent>> placed,
        Result<Prefab> loaded
    )
    {
        if (!loaded.Ok)
        {
            _log.Error($"The project's player was not spawned: {loaded.Error}");

            return [];
        }

        // Where the player goes: the first of the placed tagged spawn, so the globals of a domain before its chunks.
        Transform? spawn = placed
            .Where(entity => entity.Any(component => component is Tags tags && tags.Has(Tag.Spawn)))
            .SelectMany(entity => entity.OfType<Transform>())
            .Cast<Transform?>()
            .FirstOrDefault();
        if (spawn is not { } at)
        {
            _log.Warn($"{GetName(domain)} has no entity tagged spawn, so the player is put at its origin.");

            return AddSpawn(prefab, loaded.Value, new Transform());
        }

        return AddSpawn(prefab, loaded.Value, new Transform { Position = at.Position, Rotation = at.Rotation });
    }
}

/// <summary>
/// What a load of the world loads, as <c>Loading Samples...</c>, and what it does now, as <c>Reading...</c>.
/// </summary>
public sealed record LoadingText(string What, string Step);
