using System.Collections.Immutable;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Media;
using Magic.Projects;
using Magic.Testing;
using Magic.Utils;
using Magic.Worlds;
using Xunit;

namespace Magic.Tests.Worlds;

/// <summary>
/// The world: how it opens a domain, saves, restores and flushes.
/// </summary>
/// <remarks>
/// Each part of each prefab that a domain places becomes an entity, with the owner that names its part. A flush frees
/// the script state that a save kept and that no entity holds. It waits for a load that runs, and it leaves the state
/// that a save still writes.
/// </remarks>
[Collection<ArchWorlds>]
public sealed class WorldTests
{
    private const float ChunkSize = 16;

    // A second domain file, which the same importer reads as the yard.
    private const ulong FieldId = 3;

    private const ulong ScriptId = 9;

    [Fact]
    public void OpenMakesAnEntityForEachPartThatTheDomainPlaces()
    {
        using TestRun run = CreateRun(
            CreateTree(),
            CreateYard(new Chunk(0, 0, 0, new AssetHandle<Prefab>(Scene.TreeId)))
        );

        Open(run);

        Assert.Equal(2, run.GetEntities().Length);
    }

    [Fact]
    public void OpenListsTheDomain()
    {
        using TestRun run = CreateRun(
            CreateTree(),
            CreateYard(new Chunk(0, 0, 0, new AssetHandle<Prefab>(Scene.TreeId)))
        );

        AssetHandle<Domain> yard = Open(run);

        Assert.Equal([yard], run.Get<World>().Domains);
    }

    [Fact]
    public void OpenTakesThePlaceOfTheOpenDomain()
    {
        using TestRun run = CreateRun(
            CreateTree(),
            CreateYard(new Chunk(0, 0, 0, new AssetHandle<Prefab>(Scene.TreeId)))
        );
        Open(run);
        AssetHandle<Domain> field = new(FieldId);

        Open(run, field);

        Assert.Equal([field], run.Get<World>().Domains);
    }

    [Fact]
    public void OpenTellsTheGemsEachStepOfTheLoadInOrder()
    {
        List<string> steps = [];
        using TestRun run = CreateRun(
            CreateTree(),
            CreateYard(new Chunk(0, 0, 0, new AssetHandle<Prefab>(Scene.TreeId))),
            gem => gem.Provides(_ => new Listener(steps))
        );

        Open(run);

        // The world that was unloads first, and the loading screen unloads before the domain arrives.
        Assert.Equal(["Read", "Unloaded", "Loading", "Unloaded", "Arrived"], steps);
    }

    [Fact]
    public void APrefabPlacedTwoTimesGivesEachEntityItsOwnPart()
    {
        AssetHandle<Prefab> tree = new(1);
        using TestRun run = CreateRun(CreateTree(), CreateYard(new Chunk(0, 0, 0, tree), new Chunk(1, 0, 0, tree)));
        Open(run);
        World world = run.Get<World>();

        Dictionary<Owner, PlacedPart> placed = world.GetPlaced();

        Assert.Equal(4, placed.Count);
    }

    [Fact]
    public void APartOfAPrefabPlacedTwoTimesIsWhereItsOwnChunkIs()
    {
        AssetHandle<Prefab> tree = new(1);
        using TestRun run = CreateRun(CreateTree(), CreateYard(new Chunk(0, 0, 0, tree), new Chunk(1, 0, 0, tree)));
        Open(run);
        World world = run.Get<World>();

        Dictionary<Owner, PlacedPart> placed = world.GetPlaced();

        Assert.Equal(
            [0, 0, ChunkSize, ChunkSize],
            placed.OrderBy(static pair => pair.Key.Index).Select(static pair => pair.Value.At.Position.X)
        );
    }

    [Fact]
    public void EachEntityOfAnOpenDomainHasAPlacedPart()
    {
        AssetHandle<Prefab> tree = new(1);
        using TestRun run = CreateRun(CreateTree(), CreateYard(new Chunk(0, 0, 0, tree), new Chunk(1, 0, 0, tree)));
        Open(run);
        World world = run.Get<World>();
        List<Owner> owners = [];
        foreach (EcsChunk<Owner> chunk in world.Query<Owner>())
        {
            owners.AddRange(chunk.First.ToArray());
        }

        Dictionary<Owner, PlacedPart> placed = world.GetPlaced();

        Assert.All(owners, owner => Assert.True(placed.ContainsKey(owner)));
    }

    [Fact]
    public void SaveGivesAFailureWhenNoGemGivesASerializer()
    {
        using TestRun run = CreateRun(
            CreateTree(),
            CreateYard(new Chunk(0, 0, 0, new AssetHandle<Prefab>(Scene.TreeId)))
        );
        Open(run);

        Result<byte[]> saved = Finish(run, run.Get<World>().SaveAsync(CancellationToken.None));

        Assert.False(saved.Ok);
    }

    [Fact]
    public void RestoreOpensTheDomainsOfTheSave()
    {
        using TestRun run = CreateSaveRun();
        AssetHandle<Domain> yard = Open(run);
        byte[] saved = Save(run);

        Restore(run, saved);

        Assert.Equal([yard], run.Get<World>().Domains);
    }

    [Fact]
    public void RestoreGivesAPlacedEntityTheStateThatItHadAtTheSave()
    {
        using TestRun run = CreateSaveRun();
        Open(run);
        World world = run.Get<World>();
        Entity moved = run.GetEntities()[0];
        world.Mutate<Transform>(moved).Position = new Vector3(5, 0, 0);
        byte[] saved = Save(run);
        world.Mutate<Transform>(moved).Position = new Vector3(9, 0, 0);

        Restore(run, saved);

        Assert.Contains(5, run.GetEntities().Select(entity => world.Get<Transform>(entity).Position.X));
    }

    [Fact]
    public void RestoreBringsBackAPlacedEntityThatWasDestroyedAfterTheSave()
    {
        using TestRun run = CreateSaveRun();
        Open(run);
        World world = run.Get<World>();
        byte[] saved = Save(run);
        world.Destroy(run.GetEntities()[0]);

        Restore(run, saved);

        Assert.Equal(2, run.GetEntities().Length);
    }

    [Fact]
    public void RestoreLeavesOutAPlacedEntityThatWasDestroyedBeforeTheSave()
    {
        using TestRun run = CreateSaveRun();
        Open(run);
        World world = run.Get<World>();
        world.Destroy(run.GetEntities()[0]);
        byte[] saved = Save(run);

        Restore(run, saved);

        Assert.Single(run.GetEntities());
    }

    [Fact]
    public void RestoreBringsBackAnEntityThatNoDomainPlaced()
    {
        using TestRun run = CreateSaveRun();
        Open(run);
        World world = run.Get<World>();
        Entity made = world.Create([new Transform()]);
        byte[] saved = Save(run);
        world.Destroy(made);

        Restore(run, saved);

        Assert.Equal(3, run.GetEntities().Length);
    }

    [Fact]
    public void RestoreSetsThePauseOfTheSave()
    {
        using TestRun run = CreateSaveRun();
        Open(run);
        World world = run.Get<World>();
        world.IsPaused = true;
        byte[] saved = Save(run);
        world.IsPaused = false;

        Restore(run, saved);

        Assert.True(world.IsPaused);
    }

    [Fact]
    public void AFlushFreesTheStateOfASaveThatNoEntityHolds()
    {
        using TestRun run = CreateSceneRun();
        ScriptValues state = run.Get<World>().ScriptValueSets.AddState([CreateValue("health", "3")]);

        Flush(run);

        Assert.Empty(run.Get<World>().ScriptValueSets.Get(state));
    }

    [Fact]
    public void AFlushKeepsTheStateOfASaveThatAnEntityHolds()
    {
        using TestRun run = CreateSceneRun();
        AssetHandle<Script> script = new(ScriptId);
        ScriptContainer scripts = default;
        scripts.Add(script);
        scripts.Keep(script, run.Get<World>().ScriptValueSets.AddState([CreateValue("health", "4")]));
        ScriptValues state = scripts[0].Values;
        run.Get<World>().Create([scripts]);

        Flush(run);

        Assert.Single(run.Get<World>().ScriptValueSets.Get(state));
    }

    [Fact]
    public void AFlushThatStartsDuringAnOpenDoesNotEndBeforeTheDomainArrived()
    {
        Arrival arrival = new();
        using TestRun run = CreateSceneRun(gem => gem.Provides(_ => arrival));
        World world = run.Get<World>();
        Task<Result> open = world.OpenAsync(new AssetHandle<Domain>(Scene.YardId), null, CancellationToken.None);

        Task flush = world.FlushAsync(CancellationToken.None);
        arrival.Follow(flush);
        run.UpdateUntil(() => open.IsCompleted && flush.IsCompleted);

        Assert.Equal([false], arrival.WasFlushDone);
    }

    [Fact]
    public void AFlushLeavesTheStateWhileASaveStillWrites()
    {
        SlowSerializer serializer = new();
        using TestRun run = CreateSceneRun(gem => gem.Provides<ISaveSerializer>(_ => serializer));
        World world = run.Get<World>();
        Task<Result> open = world.OpenAsync(new AssetHandle<Domain>(Scene.YardId), null, CancellationToken.None);
        run.UpdateUntil(() => open.IsCompleted);
        Task<Result<byte[]>> saving = world.SaveAsync(CancellationToken.None);
        run.UpdateUntil(() => serializer.IsWriting);
        ScriptValues state = run.Get<World>().ScriptValueSets.AddState([CreateValue("health", "5")]);

        Flush(run);

        // The write ends before the check, so that a check that fails leaves no thread that waits.
        bool isKept = !world.ScriptValueSets.Get(state).IsEmpty;
        serializer.Release();
        run.Wait(saving);
        Assert.True(isKept);
    }

    // A prefab of two parts: a trunk and its crown above it.
    private static Prefab CreateTree() =>
        new()
        {
            Parts =
            [
                new PrefabPart { Name = "Trunk", Components = [new Transform()] },
                new PrefabPart { Name = "Crown", Components = [new Transform { Position = new Vector3(0, 4, 0) }] },
            ],
        };

    private static KeyValuePair<string, JsonElement> CreateValue(string name, string json) =>
        KeyValuePair.Create(name, JsonElement.Parse(json));

    private static Domain CreateYard(params ImmutableArray<Chunk> chunks) =>
        new() { ChunkSize = ChunkSize, Chunks = chunks };

    // A run with the ECS, whose project holds the files of the scene and a second domain file.
    private static TestRun CreateRun(Prefab tree, Domain yard, params ReadOnlySpan<Action<GemDescription>> gems) =>
        new(
            [.. Scene.Assets, new TestAsset("Field.domain", FieldId, nameof(Domain))],
            [
                ArchEcs.Registration.Register,
                gem =>
                    gem.Provides(_ => new FixedImporter<Prefab>(".prefab", tree))
                        .Provides(_ => new FixedImporter<Domain>(".domain", yard)),
                .. gems,
            ]
        );

    // A run with the ECS, whose project holds the files of the scene.
    private static TestRun CreateSceneRun(params ReadOnlySpan<Action<GemDescription>> gems) =>
        new(Scene.Assets, [ArchEcs.Registration.Register, Scene.Register, .. gems]);

    // A run that can save, with the tree in one chunk of the yard.
    private static TestRun CreateSaveRun() =>
        CreateRun(
            CreateTree(),
            CreateYard(new Chunk(0, 0, 0, new AssetHandle<Prefab>(Scene.TreeId))),
            gem => gem.Provides<ISaveSerializer>(_ => new Kept())
        );

    // Opens the yard, and runs the frames of the world until it is open.
    private static AssetHandle<Domain> Open(TestRun run) => Open(run, new AssetHandle<Domain>(Scene.YardId));

    private static AssetHandle<Domain> Open(TestRun run, AssetHandle<Domain> yard)
    {
        Finish(run, run.Get<World>().OpenAsync(yard, null, CancellationToken.None));

        return yard;
    }

    private static byte[] Save(TestRun run)
    {
        Result<byte[]> saved = Finish(run, run.Get<World>().SaveAsync(CancellationToken.None));

        return saved.Ok ? saved.Value : throw new InvalidOperationException($"The save failed: {saved.Error}");
    }

    private static void Restore(TestRun run, byte[] saved) =>
        Finish(run, run.Get<World>().RestoreAsync(saved, null, CancellationToken.None));

    // Runs the frames of the world until a flush ends. A flush that failed fails the test here.
    private static void Flush(TestRun run)
    {
        Task flush = run.Get<World>().FlushAsync(CancellationToken.None);
        run.UpdateUntil(() => flush.IsCompleted);
        if (!flush.IsCompletedSuccessfully)
            throw new InvalidOperationException("The flush failed.", flush.Exception);
    }

    // Runs the frames of the world until the task ends, and gives its result.
    private static T Finish<T>(TestRun run, Task<T> task)
    {
        run.UpdateUntil(() => task.IsCompleted);

        return run.Wait(task);
    }

    // Keeps the name of each step of a load that the world tells it, in the order that they come.
    private sealed class Listener(List<string> steps) : IHookIntoDomainLoading
    {
        public Task OnDomainReadAsync(ImmutableArray<ImmutableArray<IComponent>> entities, CancellationToken cancel)
        {
            steps.Add("Read");

            return Task.CompletedTask;
        }

        public Task OnDomainUnloadedAsync(CancellationToken cancel)
        {
            steps.Add("Unloaded");

            return Task.CompletedTask;
        }

        public Task OnDomainLoadingAsync(ImmutableArray<ImmutableArray<IComponent>> entities, CancellationToken cancel)
        {
            steps.Add("Loading");

            return Task.CompletedTask;
        }

        public Task OnDomainArrivedAsync(CancellationToken cancel)
        {
            steps.Add("Arrived");

            return Task.CompletedTask;
        }
    }

    // Keeps each save in memory: the bytes of a save are its number.
    private sealed class Kept : ISaveSerializer
    {
        private readonly List<SaveData> _saves = [];

        public Result<byte[]> Write(SaveData data)
        {
            _saves.Add(data);

            return Result.Success<byte[]>([(byte)(_saves.Count - 1)]);
        }

        public Result<SaveData> Read(ReadOnlySpan<byte> bytes) => Result.Success(_saves[bytes[0]]);
    }

    // Keeps whether the flush had ended each time that a domain arrived.
    private sealed class Arrival : IHookIntoDomainLoading
    {
        // The open waits for the flush to start. Without it, the open can end before OpenAsync returns its task.
        private readonly TaskCompletionSource<Task> _flush = new();

        public List<bool> WasFlushDone { get; } = [];

        public void Follow(Task flush) => _flush.SetResult(flush);

        public Task OnDomainLoadingAsync(
            ImmutableArray<ImmutableArray<IComponent>> entities,
            CancellationToken cancel
        ) => _flush.Task.WaitAsync(cancel);

        public async Task OnDomainArrivedAsync(CancellationToken cancel)
        {
            Task flush = await _flush.Task.ConfigureAwait(false);
            WasFlushDone.Add(flush.IsCompleted);
        }
    }

    // Writes a save only after the test lets it, so that the test acts while the save still writes.
    private sealed class SlowSerializer : ISaveSerializer
    {
        private bool _isWriting;

        private bool _isReleased;

        public bool IsWriting => Volatile.Read(ref _isWriting);

        public void Release() => Volatile.Write(ref _isReleased, true);

        public Result<byte[]> Write(SaveData data)
        {
            Volatile.Write(ref _isWriting, true);
            SpinWait.SpinUntil(() => Volatile.Read(ref _isReleased));

            return Result.Success<byte[]>([]);
        }

        public Result<SaveData> Read(ReadOnlySpan<byte> bytes) => Result.Failure("The test reads no save.");
    }
}
