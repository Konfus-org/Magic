using System.Collections.Immutable;
using System.Linq;
using System.Numerics;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Media;
using Magic.Testing;
using Magic.Utils;
using Magic.Worlds;
using Xunit;

namespace Magic.Tests.Worlds;

/// <summary>
/// The world opens a domain: each part of each prefab that the domain places becomes an entity, with the owner that
/// names its part.
/// </summary>
public sealed class WorldTests
{
    private const float ChunkSize = 16;

    [Fact]
    public void OpenMakesAnEntityForEachPartThatTheDomainPlaces()
    {
        using TestRun run = CreateRun(Tree(), Yard(new Chunk(0, 0, 0, new AssetHandle<Prefab>(1))));

        Open(run);

        Assert.Equal(2, CountEntities(run.Get<World>()));
    }

    [Fact]
    public void OpenListsTheDomain()
    {
        using TestRun run = CreateRun(Tree(), Yard(new Chunk(0, 0, 0, new AssetHandle<Prefab>(1))));

        AssetHandle<Domain> yard = Open(run);

        Assert.Equal([yard], run.Get<World>().Domains);
    }

    [Fact]
    public void OpenTakesThePlaceOfTheOpenDomain()
    {
        using TestRun run = CreateRun(Tree(), Yard(new Chunk(0, 0, 0, new AssetHandle<Prefab>(1))));
        Open(run);
        AssetHandle<Domain> field = run.WriteAsset<Domain>("Field.domain", 3, string.Empty);
        run.TakeAssetChanges();

        Open(run, field);

        Assert.Equal([field], run.Get<World>().Domains);
    }

    [Fact]
    public void OpenTellsTheGemsEachStepOfTheLoadInOrder()
    {
        List<string> steps = [];
        using TestRun run = CreateRun(
            Tree(),
            Yard(new Chunk(0, 0, 0, new AssetHandle<Prefab>(1))),
            new Listener(steps)
        );

        Open(run);

        // The world that was unloads first, and the loading screen unloads before the domain arrives.
        Assert.Equal(["Read", "Unloaded", "Loading", "Unloaded", "Arrived"], steps);
    }

    [Fact]
    public void APrefabPlacedTwoTimesGivesEachEntityItsOwnPart()
    {
        AssetHandle<Prefab> tree = new(1);
        using TestRun run = CreateRun(Tree(), Yard(new Chunk(0, 0, 0, tree), new Chunk(1, 0, 0, tree)));
        Open(run);
        World world = run.Get<World>();

        Dictionary<Owner, PlacedPart> placed = world.GetPlaced();

        Assert.Equal(4, placed.Count);
    }

    [Fact]
    public void APartOfAPrefabPlacedTwoTimesIsWhereItsOwnChunkIs()
    {
        AssetHandle<Prefab> tree = new(1);
        using TestRun run = CreateRun(Tree(), Yard(new Chunk(0, 0, 0, tree), new Chunk(1, 0, 0, tree)));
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
        using TestRun run = CreateRun(Tree(), Yard(new Chunk(0, 0, 0, tree), new Chunk(1, 0, 0, tree)));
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
        using TestRun run = CreateRun(Tree(), Yard(new Chunk(0, 0, 0, new AssetHandle<Prefab>(1))));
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
        Entity moved = GetEntities(world)[0];
        world.Mutate<Transform>(moved).Position = new Vector3(5, 0, 0);
        byte[] saved = Save(run);
        world.Mutate<Transform>(moved).Position = new Vector3(9, 0, 0);

        Restore(run, saved);

        Assert.Contains(5, GetEntities(world).Select(entity => world.Get<Transform>(entity).Position.X));
    }

    [Fact]
    public void RestoreBringsBackAPlacedEntityThatWasDestroyedAfterTheSave()
    {
        using TestRun run = CreateSaveRun();
        Open(run);
        World world = run.Get<World>();
        byte[] saved = Save(run);
        world.Destroy(GetEntities(world)[0]);

        Restore(run, saved);

        Assert.Equal(2, CountEntities(world));
    }

    [Fact]
    public void RestoreLeavesOutAPlacedEntityThatWasDestroyedBeforeTheSave()
    {
        using TestRun run = CreateSaveRun();
        Open(run);
        World world = run.Get<World>();
        world.Destroy(GetEntities(world)[0]);
        byte[] saved = Save(run);

        Restore(run, saved);

        Assert.Equal(1, CountEntities(world));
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

        Assert.Equal(3, CountEntities(world));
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

    // A prefab of two parts: a trunk and its crown above it.
    private static Prefab Tree() =>
        new()
        {
            Parts =
            [
                new PrefabPart { Name = "Trunk", Components = [new Transform()] },
                new PrefabPart { Name = "Crown", Components = [new Transform { Position = new Vector3(0, 4, 0) }] },
            ],
        };

    private static Domain Yard(params ImmutableArray<Chunk> chunks) => new() { ChunkSize = ChunkSize, Chunks = chunks };

    // A run with the ECS, and with the tree and the yard as the assets 1 and 2 of its project.
    private static TestRun CreateRun(Prefab tree, Domain yard, Listener? listener = null, bool canSave = false)
    {
        TestRun run = new(
            ArchEcs.Registration.Register,
            gem =>
                gem.Provides(_ => new FixedImporter<Prefab>(".prefab", tree))
                    .Provides(_ => new FixedImporter<Domain>(".domain", yard)),
            gem => gem.Provides(_ => listener ?? new Listener([])),
            gem =>
            {
                if (canSave)
                    gem.Provides<ISaveSerializer>(_ => new Kept());
            }
        );
        run.WriteAsset<Prefab>("Tree.prefab", 1, string.Empty);
        run.WriteAsset<Domain>("Yard.domain", 2, string.Empty);
        run.TakeAssetChanges();

        return run;
    }

    // A run that can save, with the tree in one chunk of the yard.
    private static TestRun CreateSaveRun() =>
        CreateRun(Tree(), Yard(new Chunk(0, 0, 0, new AssetHandle<Prefab>(1))), canSave: true);

    // Opens the yard, and runs the frames of the world until it is open.
    private static AssetHandle<Domain> Open(TestRun run) => Open(run, new AssetHandle<Domain>(2));

    private static AssetHandle<Domain> Open(TestRun run, AssetHandle<Domain> yard)
    {
        Finish(run, run.Get<World>().OpenAsync(yard, null, CancellationToken.None));

        return yard;
    }

    private static byte[] Save(TestRun run)
    {
        Result<byte[]> saved = Finish(run, run.Get<World>().SaveAsync(CancellationToken.None));
        Assert.True(saved.Ok);

        return saved.Value;
    }

    private static void Restore(TestRun run, byte[] saved) =>
        Finish(run, run.Get<World>().RestoreAsync(saved, null, CancellationToken.None));

    // Runs the frames of the world until the task ends, and gives its result.
    private static T Finish<T>(TestRun run, Task<T> task)
    {
        run.UpdateUntil(() => task.IsCompleted);

        return run.Wait(task);
    }

    private static List<Entity> GetEntities(World world)
    {
        List<Entity> entities = [];
        foreach (EcsChunk chunk in world.Query())
        {
            entities.AddRange(chunk.Entities);
        }

        return entities;
    }

    private static int CountEntities(World world) => GetEntities(world).Count;

    /// <summary>
    /// Keeps the name of each step of a load that the world tells it, in the order that they come.
    /// </summary>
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

    /// <summary>
    /// Keeps each save in memory: the bytes of a save are its number.
    /// </summary>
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
}
