using System.Collections.Immutable;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using Magic.Debugging;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Events;
using Magic.Media;
using Magic.Projects;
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
/// domain placed has its <see cref="Owner"/>, for saves and for when the domain opens again. Make entity calls on the
/// game thread. Make the other calls on any thread.
/// </remarks>
public sealed class World : Disposable, IEcs, IWorldClock
{
    private const double CoverFadeSec = 0.4; // PROTO

    // The settle ends when both limits pass: a gem that never settles ends it, a low frame rate alone does not.
    private const double SettleLimitSec = 5; // PROTO

    private const uint SettleLimitFrames = 120; // PROTO

    private const string NoEcs = "no gem the project lists provides the ECS (IEcs), so the world holds no entities.";

    private const string NoSaveSerializer =
        "no gem the project lists provides the save serializer (ISaveSerializer), so nothing is saved and a restart keeps no world state.";

    private readonly Assets _assets;

    private readonly EventCoordinator _events;

    private readonly Threads _threads;

    private readonly App _app;

    // Held while work on the world runs, so that the work runs in turn.
    private readonly SemaphoreSlim _turn;

    // Each open domain as it was read, which a save and a reopen compare the entities with. Game thread.
    private readonly Dictionary<AssetHandle<Domain>, DomainRead> _read = [];

    private IEcs? _ecs;

    private ISaveSerializer? _serializer;

    private volatile LoadingText? _loading;

    // Pump completes it when the next frame starts, and replaces it for the frame after. Game thread.
    private TaskCompletionSource _frameStarting = new();

    private ImmutableArray<IHookIntoDomainLoading> _hooks = [];

    private ImmutableArray<Func<ImmutableArray<ImmutableArray<IComponent>>, CancellationToken, Task>> _domainLoading =
    [];

    private ImmutableArray<Func<CancellationToken, Task>> _domainArrived = [];

    private ImmutableArray<IHookIntoWorldSave> _saveHooks = [];

    // The write of the last save, which reads the script values of the world that it took. Game thread.
    private Task _saving = Task.CompletedTask;

    internal World(Assets assets, EventCoordinator events, Threads threads, App app)
    {
        _assets = assets;
        _events = events;
        _threads = threads;
        _app = app;
        _turn = Track(new SemaphoreSlim(1, 1));
    }

    /// <summary>
    /// Whether a domain or a saved world replaces what is in the world, from the first fade until the last.
    /// </summary>
    public bool IsLoading { get; private set; }

    /// <summary>
    /// The start of the run's world: the world that the last run saved, or the entry point. It ends when the first
    /// domain is open, so a console can hold the typed lines until then.
    /// </summary>
    public Task Started { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// What the load that runs loads and does now, as a debug UI shows it; null while none runs. Any thread.
    /// </summary>
    public LoadingText? Loading => _loading;

    /// <summary>
    /// How much a cover of one colour hides the window: 0 shows the window, 1 hides it. It is 0 outside a load.
    /// </summary>
    /// <remarks>
    /// Read it on any thread.
    /// </remarks>
    public float CoverOpacity
    {
        get => Volatile.Read(ref field);
        private set => Volatile.Write(ref field, value);
    }

    /// <summary>
    /// Whether the time of the world stands still, with no fixed steps, from the next frame.
    /// </summary>
    /// <remarks>
    /// It is ignored while the loading screen shows, because the gems can need steps to get ready. While the cover is
    /// full, the time of the world stands still however it is set.
    /// </remarks>
    public bool IsPaused { get; set; }

    /// <summary>
    /// How fast the time of the world runs against real time, from the next frame.
    /// </summary>
    /// <remarks>
    /// A value below 0 is 0. It is ignored while the loading screen shows or the cover is full.
    /// </remarks>
    public float TimeScale
    {
        get;
        set => field = Math.Max(value, 0);
    } = 1;

    /// <summary>
    /// The domains open, in the order they came. It is empty while the loading screen shows.
    /// </summary>
    public ImmutableArray<AssetHandle<Domain>> Domains { get; private set; } = [];

    /// <summary>
    /// The last frame whose hooks before Render ran. Set it on the game thread, and read it on any thread.
    /// </summary>
    internal uint PublishedFrame
    {
        get => Volatile.Read(ref field);
        set => Volatile.Write(ref field, value);
    }

    /// <summary>
    /// The newest published frame that the render thread drew, or one after it. Set it on the render thread.
    /// </summary>
    internal uint DrawnFrame
    {
        get => Volatile.Read(ref field);
        set => Volatile.Write(ref field, value);
    }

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
        long saveStart = Metrics.WorldLoadDurations.Start();
        Task<Result<byte[]>> saving;
        using (await EnterTurnAsync(cancel).ConfigureAwait(false))
        {
            await _threads.Enter(EngineThread.Game);
            saving = StartSaveAsync();
        }

        Result<byte[]> bytes = await saving.ConfigureAwait(false);
        RecordLoad(saveStart, "save");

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

        long restoreStart = Metrics.WorldLoadDurations.Start();

        // The read makes the script values of the save, which no entity holds until the world is in. It is in the
        // turn, so that no save and no flush frees them before that.
        using Subscription turn = await EnterTurnAsync(cancel).ConfigureAwait(false);
        Result<SaveData> read = serializer.Read(bytes);
        if (!read.Ok)
            return Result.Failure(read.Error);

        SaveData saved = read.Value;
        await _threads.Enter(EngineThread.Game);
        if (_ecs is null)
        {
            RecordLoad(restoreStart, "restore");

            return Result.Failure(NoEcs);
        }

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
            {
                RecordLoad(restoreStart, "restore");

                return Result.Failure($"{GetName(saved.Domains[i])} does not open: {reads[i].Error}");
            }
        }

        ImmutableArray<DomainRead> domains = [.. reads.Select(static domain => domain.Value)];
        ImmutableArray<ImmutableArray<IComponent>> entities = await Task.Run(
                () => saved.Changes.ApplyTo(GetPlacedByKey(domains)),
                cancel
            )
            .ConfigureAwait(false);
        await ReplaceAsync(
                entities,
                await screen.ConfigureAwait(false),
                isClearingGlobals: true,
                () =>
                {
                    foreach (DomainRead domain in domains)
                    {
                        _read[domain.Handle] = domain;
                        Domains = Domains.Add(domain.Handle);
                    }

                    CreateEntities(entities);
                    IsPaused = saved.Changes.IsPaused;
                    TimeScale = saved.Changes.TimeScale;
                    Log.Info($"Put the world back: {entities.Length} entities in {domains.Length} domains.");
                },
                progress,
                cancel
            )
            .ConfigureAwait(false);
        RecordLoad(restoreStart, "restore");

        return Result.Success();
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
            return Result.Failure($"The domain does not open: {NoEcs}");

        long openStart = Metrics.WorldLoadDurations.Start();
        ShowLoading($"Loading {GetName(domain)}...", "Reading...", progress);

        // The loading screen and the player are read at the same time as the domain.
        Task<ImmutableArray<ImmutableArray<IComponent>>> screen = ReadLoadingScreenAsync();
        AssetHandle<Prefab> playerPrefab = _app.Project?.Player ?? AssetHandle<Prefab>.None;
        Task<Result<Prefab>> playerRead = _assets.LoadAsync(playerPrefab, progress, cancel);
        Result<DomainRead> read = await ReadDomainAsync(domain, progress, cancel).ConfigureAwait(false);
        Result<Prefab> playerLoaded = await playerRead.ConfigureAwait(false);
        ImmutableArray<ImmutableArray<IComponent>> loadingScreen = await screen.ConfigureAwait(false);
        if (!read.Ok)
            return Result.Failure($"The domain does not open: {read.Error}");

        DomainRead opened = read.Value;
        ImmutableArray<ImmutableArray<IComponent>> placed = GetEntities(opened);
        ImmutableArray<ImmutableArray<IComponent>> player =
            playerPrefab == AssetHandle<Prefab>.None ? [] : GetPlayer(domain, placed, playerLoaded);
        await ReplaceAsync(
                [.. placed, .. player],
                loadingScreen,
                isClearingGlobals: false,
                () =>
                {
                    ImmutableArray<Entity> coming = CreateEntities(placed);
                    _read[domain] = opened;
                    Domains = Domains.Add(domain);
                    Log.Info($"Opened {GetName(domain)}: {coming.Length} entities.");
                    CreateEntities(player);
                },
                progress,
                cancel
            )
            .ConfigureAwait(false);
        RecordLoad(openStart, "open_domain");

        return Result.Success();
    }

    /// <summary>
    /// Loads <paramref name="prefab"/>, puts it in the world at <paramref name="at"/>, and returns its entities.
    /// </summary>
    /// <remarks>
    /// The caller destroys the entities. When a domain replaces the world, the entities that are still there go. It
    /// returns why not when the prefab does not load or no gem gives the ECS. For a single entity, use
    /// <see cref="Create"/>.
    /// </remarks>
    public async Task<Result<ImmutableArray<Entity>>> SpawnAsync(
        AssetHandle<Prefab> prefab,
        Transform at,
        IProgress<LoadProgress>? progress,
        CancellationToken cancel
    )
    {
        if (_ecs is null)
            return Result.Failure($"Nothing spawns: {NoEcs}");

        Result<Prefab> loaded = await _assets.LoadAsync(prefab, progress, cancel).ConfigureAwait(false);
        if (!loaded.Ok)
            return Result.Failure(loaded.Error);

        ImmutableArray<ImmutableArray<IComponent>> coming = GetEntities(loaded.Value, at);
        using Subscription turn = await EnterTurnAsync(cancel).ConfigureAwait(false);
        await _threads.Enter(EngineThread.Game);

        return Result.Success(CreateEntities(coming));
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
            return Task.FromResult<Result<byte[]>>(
                Result.Failure(IsLoading ? "the world is loading." : "no domain is open.")
            );

        if (_serializer is not { } serializer)
            return Task.FromResult<Result<byte[]>>(Result.Failure(NoSaveSerializer));

        RunSaveHooks();
        FreeKeptScriptState();

        ImmutableArray<AssetHandle<Domain>> open = Domains;
        ImmutableArray<DomainRead> domains = [.. open.Select(domain => _read[domain])];

        // A copy of each entity's components: the placed by their keys, the others as made.
        Dictionary<string, IReadOnlyDictionary<string, IComponent>> placed = [];
        ImmutableArray<IReadOnlyDictionary<string, IComponent>>.Builder made = ImmutableArray.CreateBuilder<
            IReadOnlyDictionary<string, IComponent>
        >();
        foreach (EcsChunk chunk in Query())
        {
            foreach (Entity entity in chunk.Entities)
            {
                IReadOnlyDictionary<string, IComponent> components = ToByType(GetComponents(entity));
                if (Has<Owner>(entity))
                    placed[GetKey(Get<Owner>(entity))] = components;
                else
                    made.Add(components);
            }
        }

        ImmutableArray<IReadOnlyDictionary<string, IComponent>> unowned = made.ToImmutable();
        bool isPaused = IsPaused;
        float timeScale = TimeScale;
        Task<Result<byte[]>> saving = Task.Run(() =>
        {
            WorldChanges changes = WorldChanges.Between(GetPlacedByKey(domains), placed) with
            {
                Made = unowned,
                IsPaused = isPaused,
                TimeScale = timeScale,
            };

            return serializer.Write(new SaveData(open, changes));
        });
        _saving = saving;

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
        // Open again what places a prefab or domain whose file changed. The load of each waits for the new asset.
        ReadOnlySpan<AssetChanged> changedAssets = _events.GetTaken<AssetChanged>();
        if (!changedAssets.IsEmpty)
        {
            HashSet<ulong> changed = [];
            foreach (AssetChanged asset in changedAssets)
            {
                if (asset.Type == typeof(Prefab) || asset.Type == typeof(Domain))
                    changed.Add(asset.Id);
            }

            if (changed.Count > 0)
                ReopenAsync(changed, _app.Lifetime).FireAndForget();
        }

        if (_ecs is { } ecs)
            MaterialSet.SweepIfDue(ecs);

        // Let a replace waiting for this frame go on.
        TaskCompletionSource starting = _frameStarting;
        _frameStarting = new TaskCompletionSource();
        starting.SetResult();
    }

    /// <summary>
    /// Uses <paramref name="ecs"/> until the subscription is disposed. Call the Register methods on the game thread.
    /// </summary>
    internal Subscription Register(IEcs ecs)
    {
        _ecs = ecs;

        return new Subscription(() => _ecs = null);
    }

    internal Subscription Register(ISaveSerializer serializer)
    {
        _serializer = serializer;

        return new Subscription(() => _serializer = null);
    }

    internal Subscription Register(IHookIntoDomainLoading hooks)
    {
        _hooks = _hooks.Add(hooks);

        return new Subscription(() => _hooks = _hooks.Remove(hooks));
    }

    internal Subscription SubscribeDomainLoading(
        Func<ImmutableArray<ImmutableArray<IComponent>>, CancellationToken, Task> subscriber
    )
    {
        _domainLoading = _domainLoading.Add(subscriber);

        return new Subscription(() => _domainLoading = _domainLoading.Remove(subscriber));
    }

    internal Subscription SubscribeDomainArrived(Func<CancellationToken, Task> subscriber)
    {
        _domainArrived = _domainArrived.Add(subscriber);

        return new Subscription(() => _domainArrived = _domainArrived.Remove(subscriber));
    }

    internal Subscription Register(IHookIntoWorldSave hooks)
    {
        _saveHooks = _saveHooks.Add(hooks);

        return new Subscription(() => _saveHooks = _saveHooks.Remove(hooks));
    }

    /// <summary>
    /// Puts back the world that the last run saved in <paramref name="restorePoint"/>, or else opens the entry point,
    /// as <see cref="Started"/>.
    /// </summary>
    /// <remarks>
    /// The entry point is that of the project, or the default when the project names none or its own does not open.
    /// </remarks>
    internal void Start(Task<Result<byte[]>>? restorePoint, IProgress<LoadProgress>? progress, CancellationToken cancel)
    {
        Started = StartAsync(restorePoint, progress, cancel);
        Started.FireAndForget();
    }

    /// <summary>
    /// Frees the memory that the run holds and does not use: the script values that no entity holds, then what one
    /// collection that compacts gives back. Any thread.
    /// </summary>
    /// <remarks>
    /// The script values wait for a load or a save that runs, because no entity holds yet what a load brings. The
    /// collection waits for the next frame that the render thread draws, which unloads what a flush asked it to
    /// unload.
    /// </remarks>
    internal async Task FlushAsync(CancellationToken cancel)
    {
        using (await EnterTurnAsync(cancel).ConfigureAwait(false))
        {
            await _threads.Enter(EngineThread.Game);
            FreeKeptScriptState();
        }

        await WaitUntilDrawnAsync(cancel).ConfigureAwait(false);
        await _threads.Enter(EngineThread.Game);
        GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
    }

    private static void RecordLoad(long start, string phase) =>
        Metrics.WorldLoadDurations.RecordSince(start, new KeyValuePair<string, object?>(Metrics.PhaseTag, phase));

    // Records the time since start as phase, and starts the next phase.
    private static void MarkLoad(ref long start, string phase)
    {
        RecordLoad(start, phase);
        start = Metrics.WorldLoadDurations.Start();
    }

    // The entities that the files of the domains place, by their keys.
    private static Dictionary<string, IReadOnlyDictionary<string, IComponent>> GetPlacedByKey(
        ImmutableArray<DomainRead> domains
    )
    {
        ImmutableArray<IComponent>[] entities = [.. domains.SelectMany(domain => GetEntities(domain))];
        KeyValuePair<string, IReadOnlyDictionary<string, IComponent>>[] placed = new KeyValuePair<
            string,
            IReadOnlyDictionary<string, IComponent>
        >[entities.Length];

        // GetEntities puts the owner of each entity last.
        Parallel.For(0, entities.Length, i => placed[i] = new(GetKey((Owner)entities[i][^1]), ToByType(entities[i])));

        return [with(placed)];
    }

    private static Dictionary<string, IComponent> ToByType(IEnumerable<IComponent> components) =>
        components.ToDictionary(component => component.GetType().Name);

    // The key of a placed entity, the same in each run.
    private static string GetKey(Owner owner) => $"{owner.Domain.Id}/{owner.Prefab.Id}/{owner.Index}";

    // One entity for each part of the prefab, as Prefab.Place orders and places them.
    private static ImmutableArray<ImmutableArray<IComponent>> GetEntities(Prefab prefab, Transform at) =>
        ImmutableArray.CreateRange(
            prefab.Place(at),
            static placed =>
                ImmutableArray.CreateRange(
                    placed.Part.Components,
                    static (component, at) => component is Transform ? at : component,
                    placed.At
                )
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
    private static ImmutableArray<ImmutableArray<IComponent>> GetEntities(DomainRead domain)
    {
        ImmutableArray<ImmutableArray<IComponent>>.Builder entities = ImmutableArray.CreateBuilder<
            ImmutableArray<IComponent>
        >();
        Dictionary<AssetHandle<Prefab>, int> spawned = [];
        foreach (PlacedPrefab placed in domain.Prefabs)
        {
            foreach (ImmutableArray<IComponent> part in GetEntities(placed.Prefab, placed.At))
            {
                int before = spawned.GetValueOrDefault(placed.Handle);
                spawned[placed.Handle] = before + 1;
                entities.Add(part.Add(new Owner(domain.Handle, placed.Handle, before)));
            }
        }

        return entities.ToImmutable();
    }

    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "A failed world-event subscriber is logged and the world change continues; other subscribers still run."
    )]
    private static async Task RunSubscribersAsync<T>(ImmutableArray<T> subscribers, Func<T, Task> invoke, string doing)
    {
        await Task.WhenAll(subscribers.Select(RunOneAsync)).ConfigureAwait(false);

        async Task RunOneAsync(T subscriber)
        {
            try
            {
                await invoke(subscriber).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                string name = subscriber is Delegate callback
                    ? callback.Method.DeclaringType?.Name ?? callback.Method.Name
                    : typeof(T).Name;
                Log.Error($"{name} failed {doing} as the world changed, and it goes on without it: {ex}");
            }
        }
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
                Log.Error($"The world goes back to the entry point: its save does not open: {restored.Error}");
            else
                Log.Warn($"The world goes back to the entry point: it was not saved: {saved.Error}");
        }

        if (_ecs is null)
        {
            Log.Warn($"No domain opens: {NoEcs}");

            return;
        }

        AssetHandle<Domain> fallback = _assets.GetDefault<Domain>();
        AssetHandle<Domain> entry = _app.Project?.EntryPoint ?? AssetHandle<Domain>.None;
        AssetHandle<Domain> first = entry == AssetHandle<Domain>.None ? fallback : entry;
        Result opened = await OpenAsync(first, progress, cancel).ConfigureAwait(false);
        if (opened.Ok)
            return;

        Log.Error(opened.Error);
        if (first == fallback)
            return;

        Result second = await OpenAsync(fallback, progress, cancel).ConfigureAwait(false);
        if (!second.Ok)
            Log.Error($"The default domain does not open either: {second.Error}");
    }

    // Waits until no other work on the world runs. The caller then enters the game thread itself, as the await of
    // this task can continue on any thread. The end of the subscription hides the loading screen and lets the next
    // work in.
    private async Task<Subscription> EnterTurnAsync(CancellationToken cancel)
    {
        await _turn.WaitAsync(cancel).ConfigureAwait(false);

        return new Subscription(() =>
        {
            HideLoading();
            _turn.Release();
        });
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
            for (int i = 0; i < chunk.Entities.Length; i++)
            {
                foreach (ScriptSlot slot in chunk.First[i])
                {
                    held.Add(slot.Values);
                }
            }
        }

        ScriptValues.FreeUnheld(held);
    }

    private void RunSaveHooks()
    {
        foreach (IHookIntoWorldSave hook in _saveHooks)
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
        Action arrive,
        IProgress<LoadProgress>? progress,
        CancellationToken cancel
    )
    {
        IsLoading = true;
        long replaceStart = Metrics.WorldLoadDurations.Start();
        long phaseStart = replaceStart;
        try
        {
            // The gems start to load what comes now, so that it loads while the fades and the loading screen show.
            await _threads.Enter(EngineThread.Game);
            Task starting = RunHooksAsync(hooks => hooks.OnDomainReadAsync(arriving, cancel), "starting its loads");
            MarkLoad(ref phaseStart, "start_loads");

            // A world that shows fades into the cover, so that the loading screen takes its place hidden. An empty world
            // shows nothing, and a headless run shows nothing, so the loading screen takes its place at once.
            bool wasShowing = false;
            foreach (EcsChunk chunk in Query())
            {
                wasShowing |= _app.Window is not null && chunk.Entities.Length > 0;
            }

            if (wasShowing)
                await FadeCoverAsync(0, 1, cancel).ConfigureAwait(false);

            MarkLoad(ref phaseStart, "fade_out_world");

            // Everything in the world leaves but its globals, those too with isClearingGlobals. A global that stays
            // outlives the domain that owned it, so it is owned by none, as an entity made as the game runs.
            await _threads.Enter(EngineThread.Game);
            List<Entity> leaving = [];
            List<Entity> staying = [];
            foreach (EcsChunk chunk in Query())
            {
                foreach (Entity entity in chunk.Entities)
                {
                    bool isGlobal = Has<Tags>(entity) && Get<Tags>(entity).Has(Tag.Global);
                    if (isClearingGlobals || !isGlobal)
                        leaving.Add(entity);
                    else
                        staying.Add(entity);
                }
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
            MarkLoad(ref phaseStart, "clear_world");

            // The cover fades into the loading screen once a frame of it is drawn. Its time stood still behind the full
            // cover and starts with this fade. Nothing waits for it to settle.
            await _threads.Enter(EngineThread.Game);
            if (wasShowing)
            {
                await WaitUntilDrawnAsync(cancel).ConfigureAwait(false);
                await FadeCoverAsync(1, 0, cancel).ConfigureAwait(false);
            }

            MarkLoad(ref phaseStart, "fade_to_loading_screen");
            await starting.ConfigureAwait(false);
            await _threads.Enter(EngineThread.Game);
            ShowLoadingStep($"Preparing {arriving.Length} entities...", progress);
            await Task.WhenAll(
                    RunHooksAsync(hooks => hooks.OnDomainLoadingAsync(arriving, cancel), "preparing"),
                    RunSubscribersAsync(_domainLoading, subscriber => subscriber(arriving, cancel), "preparing")
                )
                .ConfigureAwait(false);
            MarkLoad(ref phaseStart, "on_domain_loading");

            // A gem that doesn't hook into domain loading may still be loading what comes.
            ShowLoadingStep("Waiting for the assets in load...", progress);
            while (_assets.HasLoadsInFlight)
            {
                await WaitForFrameAsync(cancel).ConfigureAwait(false);
            }

            MarkLoad(ref phaseStart, "loads_in_flight_wait");
            if (wasShowing)
                await FadeCoverAsync(0, 1, cancel).ConfigureAwait(false);
            else
                CoverOpacity = 1;

            MarkLoad(ref phaseStart, "fade_out_loading_screen");

            await _threads.Enter(EngineThread.Game);
            Ecs.DestroyMany(loading.AsSpan());
            await RunHooksAsync(hooks => hooks.OnDomainUnloadedAsync(cancel), "cleaning up").ConfigureAwait(false);

            MarkLoad(ref phaseStart, "unload_loading_screen");
            await _threads.Enter(EngineThread.Game);
            arrive();
            MarkLoad(ref phaseStart, "arrive");

            // The world that came holds the sets of script state that its copies take up, so the sweep waits for it:
            // what the old world held is held by nothing now.
            FreeKeptScriptState();

            await WaitUntilDrawnAsync(cancel).ConfigureAwait(false);
            ShowLoadingStep("Settling...", progress);
            MarkLoad(ref phaseStart, "wait_drawn");
            await SettleAsync(cancel).ConfigureAwait(false);
            MarkLoad(ref phaseStart, "settle");

            // The low-latency GC Program asks for seldom collects gen 2, so what the load, the unloads and the gems'
            // first copies of the arrived world threw away would stay committed: one collection that compacts and
            // decommits gives it back, behind the cover once that world's first frame is drawn.
            await _threads.Enter(EngineThread.Game);
            GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            MarkLoad(ref phaseStart, "gc");

            HideLoading();
            await FadeCoverAsync(1, 0, cancel).ConfigureAwait(false);
            MarkLoad(ref phaseStart, "fade_in");
            RecordLoad(replaceStart, "replace");
        }
        finally
        {
            IsLoading = false;
            CoverOpacity = 0;
        }
    }

    // Waits for the gems to settle what arrived, up to the settle limits. At the limit, it cancels their hooks.
    private async Task SettleAsync(CancellationToken cancel)
    {
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        Task settled = Task.WhenAll(
            RunHooksAsync(hooks => hooks.OnDomainArrivedAsync(limit.Token), "settling"),
            RunSubscribersAsync(_domainArrived, subscriber => subscriber(limit.Token), "settling")
        );
        long start = Stopwatch.GetTimestamp();
        uint lastFrame = DrawnFrame + SettleLimitFrames;
        while (
            !settled.IsCompleted
            && (Stopwatch.GetElapsedTime(start).TotalSeconds < SettleLimitSec || DrawnFrame < lastFrame)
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
            Log.Warn(
                $"The gems did not settle in {SettleLimitSec} s and {SettleLimitFrames} frames, so the world shows as it is."
            );
        }
    }

    // Fades the cover frame by frame. A headless run shows nothing, so the cover changes at once.
    private async Task FadeCoverAsync(float from, float to, CancellationToken cancel)
    {
        long start = Stopwatch.GetTimestamp();
        float done = 0;
        while (_app.Window is not null && done < 1)
        {
            CoverOpacity = float.Lerp(from, to, done);
            await WaitForFrameAsync(cancel).ConfigureAwait(false);
            done = (float)(Stopwatch.GetElapsedTime(start).TotalSeconds / CoverFadeSec);
        }

        CoverOpacity = to;
    }

    // Shows a load and its first step on the loading screen, in the log and to what follows the load's progress.
    private void ShowLoading(string loading, string step, IProgress<LoadProgress>? progress)
    {
        Log.Info(loading);
        _loading = new LoadingText(loading, string.Empty);
        ShowLoadingStep(step, progress);
    }

    private void ShowLoadingStep(string step, IProgress<LoadProgress>? progress)
    {
        Log.Info(step);
        if (_loading is not { } loading)
            return;

        _loading = loading with { Step = step };
        progress?.Report(new LoadProgress($"{loading.What} {step}", 0, 0));
    }

    private void HideLoading() => _loading = null;

    // Runs the hook on each gem at the same time. A hook that fails is logged, and the replace continues without it.
    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "Whatever a gem's hook throws, it is logged and the replace goes on; the other gems' hooks still run."
    )]
    private async Task RunHooksAsync(Func<IHookIntoDomainLoading, Task> hook, string doing)
    {
        await Task.WhenAll(_hooks.Select(RunOneAsync)).ConfigureAwait(false);

        async Task RunOneAsync(IHookIntoDomainLoading gem)
        {
            try
            {
                await hook(gem).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Log.Error(
                    $"{GemName.Of(gem.GetType())} failed {doing} as the world changed, and it goes on without it: {ex}"
                );
            }
        }
    }

    // Waits until a frame that publishes the world as it is now is drawn. Continues on the game thread.
    private async Task WaitUntilDrawnAsync(CancellationToken cancel)
    {
        uint published = PublishedFrame + 1;
        while (DrawnFrame < published)
        {
            await WaitForFrameAsync(cancel).ConfigureAwait(false);
        }
    }

    // Waits for the next frame to start, and continues on the game thread.
    private async Task WaitForFrameAsync(CancellationToken cancel)
    {
        await _frameStarting.Task.WaitAsync(cancel).ConfigureAwait(false);
        await _threads.Enter(EngineThread.Game);
    }

    // Opens again each open domain that is or places one of the changed assets.
    private async Task ReopenAsync(HashSet<ulong> changed, CancellationToken cancel)
    {
        using Subscription turn = await EnterTurnAsync(cancel).ConfigureAwait(false);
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

    // Makes the entities of the domain again from its files. A value that the game changed keeps that change.
    private async Task ReopenAsync(AssetHandle<Domain> domain, CancellationToken cancel)
    {
        Result<DomainRead> read = await ReadDomainAsync(domain, null, cancel).ConfigureAwait(false);
        if (!read.Ok)
        {
            await _threads.Enter(EngineThread.Game);
            Log.Error($"{GetName(domain)} is not opened again: {read.Error}");

            return;
        }

        // What the files make, on a worker. Nothing of the game's entities is read here, as frames run while it works.
        DomainRead was = _read[domain];
        (
            Dictionary<string, IReadOnlyDictionary<string, IComponent>> wasPlaced,
            Dictionary<string, IReadOnlyDictionary<string, IComponent>> filePlaced
        ) = await Task.Run(() => (GetPlacedByKey([was]), GetPlacedByKey([read.Value])), cancel).ConfigureAwait(false);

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
            for (int i = 0; i < chunk.Entities.Length; i++)
            {
                if (chunk.First[i].Domain != domain)
                    continue;

                leaving.Add(chunk.Entities[i]);
                now[GetKey(chunk.First[i])] = ToByType(GetComponents(chunk.Entities[i]));
            }
        }

        ImmutableArray<ImmutableArray<IComponent>> kept = WorldChanges.Between(wasPlaced, now).ApplyTo(filePlaced);
        Ecs.DestroyMany(CollectionsMarshal.AsSpan(leaving));
        ImmutableArray<Entity> made = CreateEntities(kept);
        _read[domain] = read.Value;
        Log.Info($"Opened {GetName(domain)} again: {made.Length} entities, with what changed in them kept.");
    }

    // The entities of the loading screen of the project, or else of the engine.
    private async Task<ImmutableArray<ImmutableArray<IComponent>>> ReadLoadingScreenAsync()
    {
        AssetHandle<Domain> project = _app.Project?.LoadingScreen ?? AssetHandle<Domain>.None;
        AssetHandle<Domain> screen =
            project == AssetHandle<Domain>.None
                ? _assets.Find<Domain>("Magic/Domains/Loading/Loading.domain")
                : project;
        if (screen == AssetHandle<Domain>.None)
            return [];

        Result<DomainRead> read = await ReadDomainAsync(screen, null, _app.Lifetime).ConfigureAwait(false);
        if (read.Ok)
            return GetEntities(read.Value);

        Log.Warn($"No loading screen is shown: {read.Error}");

        return [];
    }

    // Loads the domain and the prefabs that it places. A prefab that does not load is an error, and is left out.
    private async Task<Result<DomainRead>> ReadDomainAsync(
        AssetHandle<Domain> handle,
        IProgress<LoadProgress>? progress,
        CancellationToken cancel
    )
    {
        long start = Metrics.WorldLoadDurations.Start();
        try
        {
            Result<Domain> domain = await _assets.LoadAsync(handle, progress, cancel).ConfigureAwait(false);
            if (!domain.Ok)
                return Result.Failure(domain.Error);

            ImmutableArray<(AssetHandle<Prefab> Prefab, Transform At)> places = GetPlaces(domain.Value);
            if (places.Length > 0 && !_assets.CanImport<Prefab>())
                return Result.Failure($"{GetName(handle)} holds prefabs, and no gem the project lists reads them.");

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
                    Log.Error($"{GetName(handle)} goes without a prefab: {prefabs[i].Error}");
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
            RecordLoad(start, "domain_read");
        }
    }

    // The entities of the player. No domain owns them, so they stay when the domain opens again.
    private ImmutableArray<ImmutableArray<IComponent>> GetPlayer(
        AssetHandle<Domain> domain,
        ImmutableArray<ImmutableArray<IComponent>> placed,
        Result<Prefab> loaded
    )
    {
        if (!loaded.Ok)
        {
            Log.Error($"The project's player is not spawned: {loaded.Error}");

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
            Log.Warn($"{GetName(domain)} has no entity tagged spawn, so the player is put at its origin.");

            return GetEntities(loaded.Value, new Transform());
        }

        return GetEntities(loaded.Value, new Transform { Position = at.Position, Rotation = at.Rotation });
    }
}

/// <summary>
/// What a load of the world loads, as <c>Loading Samples...</c>, and what it does now, as <c>Reading...</c>.
/// </summary>
public sealed record LoadingText(string What, string Step);
