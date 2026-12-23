using System.Collections.Immutable;
using System.Linq;
using System.Numerics;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Media;
using Magic.Media.Pipeline;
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
    private static TestRun CreateRun(Prefab tree, Domain yard, Listener? listener = null)
    {
        TestRun run = new(
            ArchEcs.Registration.Register,
            gem =>
                gem.Provides(_ => new Made<Prefab>(".prefab", tree)).Provides(_ => new Made<Domain>(".domain", yard)),
            gem => gem.Provides(_ => listener ?? new Listener([]))
        );
        run.WriteAsset<Prefab>("Tree.prefab", 1, string.Empty);
        run.WriteAsset<Domain>("Yard.domain", 2, string.Empty);

        return run;
    }

    // Opens the yard, and runs the frames of the world until it is open.
    private static AssetHandle<Domain> Open(TestRun run) => Open(run, new AssetHandle<Domain>(2));

    private static AssetHandle<Domain> Open(TestRun run, AssetHandle<Domain> yard)
    {
        World world = run.Get<World>();
        Task<Result> opening = world.OpenAsync(yard, null, CancellationToken.None);
        run.UpdateUntil(() =>
        {
            world.Pump();

            return opening.IsCompleted;
        });

        return yard;
    }

    private static int CountEntities(World world)
    {
        int count = 0;
        foreach (EcsChunk chunk in world.Query())
        {
            count += chunk.Entities.Length;
        }

        return count;
    }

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
    /// Gives one asset for each file of its extension, as an importer gem gives what it reads.
    /// </summary>
    private sealed class Made<T>(string extension, T asset) : IAssetImporter<T>
        where T : IAsset<T>
    {
        public int Version => 1;

        public ImmutableArray<string> Extensions { get; } = [extension];

        public Task<Result<T>> ImportAsync(
            AssetFile file,
            IProgress<LoadProgress>? progress,
            CancellationToken cancel
        ) => Task.FromResult(Result.Success(asset));
    }
}
