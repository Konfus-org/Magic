using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Files;
using Magic.Gem;
using Magic.Media;
using Magic.Resources.Components;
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
public sealed class WorldTests
{
    private const float ChunkSize = 16;

    // A second domain file, which the same importer reads as the yard.
    private const ulong FieldId = 3;

    private const ulong BushId = 4;

    private const ulong SpawnId = 5;

    private const ulong PlayerId = 6;

    private const ulong LampId = 7;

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
        foreach (EcsChunk<Owner> chunk in world.Entities.Query<Owner>())
        {
            owners.AddRange(chunk.First.ToArray());
        }

        Dictionary<Owner, PlacedPart> placed = world.GetPlaced();

        Assert.Equal(new HashSet<Owner>(owners), [.. placed.Keys]);
    }

    [Fact]
    public void SaveGivesAFailureWhenNoGemGivesASerializer()
    {
        using TestRun run = CreateRun(
            CreateTree(),
            CreateYard(new Chunk(0, 0, 0, new AssetHandle<Prefab>(Scene.TreeId)))
        );
        Open(run);

        Result<byte[]> saved = Finish(run, run.Get<World>().SerializeAsync(CancellationToken.None));

        Assert.False(saved.Ok);
    }

    [Fact]
    public void RestoreOpensTheDomainsOfTheSave()
    {
        using TestRun run = CreateSaveRun();
        AssetHandle<Domain> yard = Open(run);
        byte[] saved = run.SaveWorld();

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
        world.Entities.Mutate<Transform>(moved).Position = new Vector3(5, 0, 0);
        byte[] saved = run.SaveWorld();
        world.Entities.Mutate<Transform>(moved).Position = new Vector3(9, 0, 0);

        Restore(run, saved);

        Assert.Contains(5, run.GetEntities().Select(entity => world.Entities.Get<Transform>(entity).Position.X));
    }

    [Fact]
    public void RestoreBringsBackAPlacedEntityThatWasDestroyedAfterTheSave()
    {
        using TestRun run = CreateSaveRun();
        Open(run);
        World world = run.Get<World>();
        byte[] saved = run.SaveWorld();
        world.Entities.Destroy(run.GetEntities()[0]);

        Restore(run, saved);

        Assert.Equal(2, run.GetEntities().Length);
    }

    [Fact]
    public void RestoreLeavesOutAPlacedEntityThatWasDestroyedBeforeTheSave()
    {
        using TestRun run = CreateSaveRun();
        Open(run);
        World world = run.Get<World>();
        world.Entities.Destroy(run.GetEntities()[0]);
        byte[] saved = run.SaveWorld();

        Restore(run, saved);

        Assert.Single(run.GetEntities());
    }

    [Fact]
    public void RestoreBringsBackAnEntityThatNoDomainPlaced()
    {
        using TestRun run = CreateSaveRun();
        Open(run);
        World world = run.Get<World>();
        Entity made = world.Entities.Create([new Transform()]);
        byte[] saved = run.SaveWorld();
        world.Entities.Destroy(made);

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
        byte[] saved = run.SaveWorld();
        world.IsPaused = false;

        Restore(run, saved);

        Assert.True(world.IsPaused);
    }

    [Fact]
    public void AFlushFreesTheStateOfASaveThatNoEntityHolds()
    {
        using TestRun run = CreateSceneRun();
        ScriptValues state = run.Get<World>().ScriptValueSets.Add([CreateValue("health", "3")]);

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
        scripts.Keep(script, run.Get<World>().ScriptValueSets.Add([CreateValue("health", "4")]));
        ScriptValues state = scripts[0].Values;
        run.Get<World>().Entities.Create([scripts]);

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
        Task<Result<byte[]>> saving = world.SerializeAsync(CancellationToken.None);

        // The write also ends after a check that fails, so that no thread goes on waiting.
        using Subscription _ = new(() =>
        {
            serializer.Release();
            run.Wait(saving);
        });
        run.UpdateUntil(() => serializer.IsWriting);
        ScriptValues state = run.Get<World>().ScriptValueSets.Add([CreateValue("health", "5")]);

        Flush(run);

        Assert.False(world.ScriptValueSets.Get(state).IsEmpty);
    }

    [Fact]
    public void OpenShowsTheLoadingScreenUntilTheDomainArrives()
    {
        Screen screen = new();
        using TestRun run = CreateTextRun(
            new TestProject { LoadingScreen = new AssetHandle<Domain>(FieldId) },
            yard: "1",
            field: "4",
            gem => gem.Provides(_ => screen)
        );
        screen.Look = () => GetHeights(run);

        Open(run);

        Assert.Equal(
            [
                [7],
                [0],
            ],
            screen.Seen
        );
    }

    [Fact]
    public void AnOpenOverAWorldHidesItBeforeTheLoadingScreenAndTheLoadingScreenBeforeTheDomain()
    {
        List<string> steps = [];
        using TestRun run = CreateSceneRun(gem => gem.Provides(_ => new Cover(steps)));
        Open(run);
        steps.Clear();

        Open(run);

        Assert.Equal(["Hide", "Show", "Hide", "Show"], steps);
    }

    [Fact]
    public void AnOpenInAnEmptyWorldHidesTheLoadingScreenAtOnce()
    {
        List<string> steps = [];
        using TestRun run = CreateSceneRun(gem => gem.Provides(_ => new Cover(steps)));

        Open(run);

        Assert.Equal(["Hide at once", "Show"], steps);
    }

    [Fact]
    public void ALoadNamesTheDomainThatItLoads()
    {
        Screen screen = new();
        using TestRun run = CreateSceneRun(gem => gem.Provides(_ => screen));
        List<string?> names = [];
        screen.Look = () =>
        {
            names.Add(run.Get<World>().Loading?.What);

            return [];
        };

        Open(run);

        Assert.Contains("Yard.domain", names.FirstOrDefault(), StringComparison.Ordinal);
    }

    [Fact]
    public void ATimeScaleBelowZeroIsZero()
    {
        using TestRun run = CreateSceneRun();
        World world = run.Get<World>();

        world.TimeScale = -2;

        Assert.Equal(0, world.TimeScale);
    }

    [Fact]
    public void SpawnOfAMissingPrefabMakesNoEntity()
    {
        using TestRun run = CreateSceneRun();

        Finish(
            run,
            run.Get<World>().SpawnAsync(new AssetHandle<Prefab>(99), new Transform(), null, CancellationToken.None)
        );

        Assert.Empty(run.GetEntities());
    }

    [Fact]
    public void OpenPutsThePlayerAtTheSpawnOfTheDomain()
    {
        using TestRun run = CreateTextRun(
            new TestProject { Player = new AssetHandle<Prefab>(PlayerId) },
            yard: "1 5",
            field: string.Empty
        );

        Open(run);

        Assert.Equal([0, 9, 9 + 30], GetHeights(run));
    }

    [Fact]
    public void OpenOfADomainWithoutASpawnPutsThePlayerAtTheOrigin()
    {
        using TestRun run = CreateTextRun(
            new TestProject { Player = new AssetHandle<Prefab>(PlayerId) },
            yard: "4",
            field: string.Empty
        );

        Open(run);

        Assert.Equal([7, 30], GetHeights(run));
    }

    [Fact]
    public void OpenOfADomainThatNamesAMissingPrefabOpensTheRest()
    {
        using TestRun run = CreateTextRun(new TestProject(), yard: "99 4", field: string.Empty);

        Open(run);

        Assert.Equal([7], GetHeights(run));
    }

    [Fact]
    public void OpenOfADomainThatNamesAMissingPrefabLogsTheDomain()
    {
        using TestRun run = CreateTextRun(new TestProject(), yard: "99 4", field: string.Empty);

        Open(run);

        Assert.Contains("Tests/Yard.domain", Assert.Single(run.Logged.Errors), StringComparison.Ordinal);
    }

    [Fact]
    public void OpenOfAMissingDomainLeavesTheWorld()
    {
        using TestRun run = CreateTextRun(new TestProject(), yard: "4", field: string.Empty);
        AssetHandle<Domain> yard = Open(run);

        Open(run, new AssetHandle<Domain>(99));

        Assert.Equal([yard], run.Get<World>().Domains);
    }

    [Fact]
    public void AnOpenWarnsWhenNoGemGivesTheEcs()
    {
        using TestRun run = new(Scene.Assets, Scene.Register);

        Finish(run, run.Get<World>().OpenAsync(new AssetHandle<Domain>(Scene.YardId), null, CancellationToken.None));

        Assert.Contains(run.Logged.Warnings, static line => line.Contains("ECS", StringComparison.Ordinal));
    }

    [Fact]
    public void AGlobalEntityOutlivesTheDomainThatReplacesTheWorld()
    {
        using TestRun run = CreateTextRun(new TestProject(), yard: "4", field: "4");
        Open(run);
        Entity global = run.Get<World>().Entities.Create([CreateTags(Tag.Global)]);

        Open(run, new AssetHandle<Domain>(FieldId));

        Assert.True(run.Get<World>().Entities.IsAlive(global));
    }

    [Fact]
    public void RestoreReplacesTheGlobalEntities()
    {
        using TestRun run = CreateSaveRun();
        Open(run);
        byte[] saved = run.SaveWorld();
        Entity global = run.Get<World>().Entities.Create([CreateTags(Tag.Global)]);

        Restore(run, saved);

        Assert.False(run.Get<World>().Entities.IsAlive(global));
    }

    [Fact]
    public void AGemThatThrowsInALoadDoesNotStopTheLoad()
    {
        using TestRun run = CreateSceneRun(static gem => gem.Provides(static _ => new Thrower()));

        Open(run);

        Assert.Equal(2, run.GetEntities().Length);
    }

    [Fact]
    public void AGemThatThrowsInALoadIsLoggedWithTheReason()
    {
        using TestRun run = CreateSceneRun(static gem => gem.Provides(static _ => new Thrower()));

        Open(run);

        Assert.Contains(run.Logged.Errors, static line => line.Contains("no soil", StringComparison.Ordinal));
    }

    [Fact]
    public void AGemThatNeverSettlesHoldsTheDomainOnlyToTheSettleLimits()
    {
        using TestRun run = CreateSceneRun(static gem => gem.Provides(static _ => new Restless()));
        World world = run.Get<World>();
        world.SettleLimitSec = 2;
        world.SettleLimitFrames = 3;
        Task<Result> open = world.OpenAsync(new AssetHandle<Domain>(Scene.YardId), null, CancellationToken.None);

        run.UpdateUntil(() =>
        {
            run.Time.Advance(TimeSpan.FromMilliseconds(500));

            return open.IsCompleted;
        });

        Assert.Contains(run.Logged.Warnings, static line => line.Contains("settle", StringComparison.Ordinal));
    }

    [Fact]
    public void SpawnPutsThePrefabUnderTheTransform()
    {
        using TestRun run = CreateTextRun(new TestProject(), yard: string.Empty, field: string.Empty);

        Finish(
            run,
            run.Get<World>()
                .SpawnAsync(
                    new AssetHandle<Prefab>(BushId),
                    new Transform { Position = new Vector3(0, 20, 0) },
                    null,
                    CancellationToken.None
                )
        );

        Assert.Equal([27], GetHeights(run));
    }

    [Fact]
    public void StartOpensTheEntryPointOfTheProject()
    {
        using TestRun run = CreateTextRun(
            new TestProject { EntryPoint = new AssetHandle<Domain>(FieldId) },
            yard: string.Empty,
            field: "4"
        );

        run.StartWorld();

        Assert.Equal([new AssetHandle<Domain>(FieldId)], run.Get<World>().Domains);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(99)]
    public void StartOpensTheDefaultDomainWhenTheEntryPointDoesNotOpen(ulong entryPoint)
    {
        using TestRun run = CreateTextRun(
            new TestProject
            {
                EntryPoint = new AssetHandle<Domain>(entryPoint),
                BuiltIn = [new TestAsset("Domains/Default.domain", 50, nameof(Domain))],
            },
            yard: string.Empty,
            field: string.Empty
        );

        run.StartWorld();

        Assert.Equal([new AssetHandle<Domain>(50)], run.Get<World>().Domains);
    }

    [Fact]
    public void AStartFromARestorePointGivesTheWorldOfTheLastRun()
    {
        Kept kept = new();
        using TestRun last = CreateTextRun(
            new TestProject(),
            yard: "4",
            field: string.Empty,
            gem => gem.Provides<ISaveSerializer>(_ => kept)
        );
        Open(last);
        last.Get<World>().Entities.Mutate<Transform>(last.GetEntities()[0]).Position = new Vector3(0, 70, 0);
        byte[] saved = last.SaveWorld();
        using TestRun run = CreateTextRun(
            new TestProject { EntryPoint = new AssetHandle<Domain>(FieldId) },
            yard: "4",
            field: string.Empty,
            gem => gem.Provides<ISaveSerializer>(_ => kept)
        );

        run.RestartWorld(Result.Success(saved));

        Assert.Equal([70], GetHeights(run));
    }

    [Fact]
    public void ARestorePointThatDoesNotReadOpensTheEntryPoint()
    {
        using TestRun run = CreateTextRun(
            new TestProject { EntryPoint = new AssetHandle<Domain>(FieldId) },
            yard: string.Empty,
            field: "4",
            static gem => gem.Provides<ISaveSerializer>(static _ => new SlowSerializer())
        );

        run.RestartWorld(Result.Success<byte[]>([]));

        Assert.Equal([new AssetHandle<Domain>(FieldId)], run.Get<World>().Domains);
    }

    [Fact]
    public void ARestorePointThatDoesNotReadIsLoggedWithTheReason()
    {
        using TestRun run = CreateTextRun(
            new TestProject { EntryPoint = new AssetHandle<Domain>(FieldId) },
            yard: string.Empty,
            field: "4",
            static gem => gem.Provides<ISaveSerializer>(static _ => new SlowSerializer())
        );

        run.RestartWorld(Result.Success<byte[]>([]));

        Assert.Contains(run.Logged.Errors, static line => line.Contains("reads no save", StringComparison.Ordinal));
    }

    [Fact]
    public void AChangeOfThePrefabFileChangesItsEntitiesInTheOpenWorld()
    {
        using TestRun run = CreateTextRun(new TestProject(), yard: "4", field: string.Empty);
        Open(run);
        using Subscription watch = WatchAssets(run);

        run.Files.WriteText("Tests/Bush.prefab", "8");
        run.UpdateUntil(() => HasReopened(run));

        Assert.Equal([8], GetHeights(run));
    }

    [Fact]
    public void AComponentThatIsAddedToThePrefabFileReachesItsEntitiesInTheOpenWorld()
    {
        using TestRun run = CreateTextRun(new TestProject(), yard: "4", field: string.Empty);
        Open(run);
        using Subscription watch = WatchAssets(run);

        run.Files.WriteText("Tests/Bush.prefab", "camera 7");
        run.UpdateUntil(() => HasReopened(run));

        Assert.True(run.Get<World>().Entities.Has<Camera>(Assert.Single(run.GetEntities())));
    }

    [Fact]
    public void AComponentThatIsRemovedFromThePrefabFileLeavesItsEntitiesInTheOpenWorld()
    {
        using TestRun run = CreateTextRun(
            new TestProject(),
            yard: LampId.ToString(CultureInfo.InvariantCulture),
            field: string.Empty
        );
        Open(run);
        using Subscription watch = WatchAssets(run);

        run.Files.WriteText("Tests/Lamp.prefab", "2");
        run.UpdateUntil(() => HasReopened(run));

        Assert.False(run.Get<World>().Entities.Has<Camera>(Assert.Single(run.GetEntities())));
    }

    [Fact]
    public void APrefabThatIsRemovedFromTheDomainFileLeavesTheOpenWorld()
    {
        using TestRun run = CreateTextRun(new TestProject(), yard: "4 1", field: string.Empty);
        Open(run);
        using Subscription watch = WatchAssets(run);

        run.Files.WriteText("Tests/Yard.domain", "4");
        run.UpdateUntil(() => HasReopened(run));

        Assert.Equal([7], GetHeights(run));
    }

    [Fact]
    public void AChangeOfTheDomainFileChangesTheOpenWorld()
    {
        using TestRun run = CreateTextRun(new TestProject(), yard: "4", field: string.Empty);
        Open(run);
        using Subscription watch = WatchAssets(run);

        run.Files.WriteText("Tests/Yard.domain", "4 1");
        run.UpdateUntil(() => HasReopened(run));

        Assert.Equal([0, 7], GetHeights(run));
    }

    [Fact]
    public void AChangeOfThePrefabFileKeepsWhatTheGameChanged()
    {
        using TestRun run = CreateTextRun(new TestProject(), yard: "4", field: string.Empty);
        Open(run);
        run.Get<World>().Entities.Mutate<Transform>(run.GetEntities()[0]).Position = new Vector3(0, 70, 0);
        using Subscription watch = WatchAssets(run);

        run.Files.WriteText("Tests/Bush.prefab", "8 9");
        run.UpdateUntil(() => HasReopened(run));

        Assert.Equal([9, 70], GetHeights(run));
    }

    [Fact]
    public void AFieldThatChangesInThePrefabFileReachesAComponentWhoseOtherFieldTheGameChanged()
    {
        using TestRun run = CreateTextRun(new TestProject(), yard: "4", field: string.Empty);
        Open(run);
        run.Get<World>().Entities.Mutate<Transform>(run.GetEntities()[0]).Scale = new Vector3(2, 2, 2);
        using Subscription watch = WatchAssets(run);

        run.Files.WriteText("Tests/Bush.prefab", "8");
        run.UpdateUntil(() => HasReopened(run));

        Transform at = run.Get<World>().Entities.Get<Transform>(Assert.Single(run.GetEntities()));
        Assert.Equal((8, 2), (at.Position.Y, at.Scale.X));
    }

    [Fact]
    public void AComponentThatThePrefabFileLosesGoesAlsoWhenTheGameChangedIt()
    {
        using TestRun run = CreateTextRun(
            new TestProject(),
            yard: LampId.ToString(CultureInfo.InvariantCulture),
            field: string.Empty
        );
        Open(run);
        run.Get<World>().Entities.Mutate<Camera>(run.GetEntities()[0]).Near = 3;
        using Subscription watch = WatchAssets(run);

        run.Files.WriteText("Tests/Lamp.prefab", "2");
        run.UpdateUntil(() => HasReopened(run));

        Assert.False(run.Get<World>().Entities.Has<Camera>(Assert.Single(run.GetEntities())));
    }

    [Fact]
    public void AChangeOfThePrefabFileChangesTheEntitiesThatTheGameSpawnedFromIt()
    {
        using TestRun run = CreateTextRun(new TestProject(), yard: "4", field: string.Empty);
        Open(run);
        Spawn(run, BushId, height: 20);
        using Subscription watch = WatchAssets(run);

        run.Files.WriteText("Tests/Bush.prefab", "8");
        run.UpdateUntil(() => HasReopened(run));

        Assert.Equal([8, 28], GetHeights(run));
    }

    [Fact]
    public void AChangeOfThePrefabFileChangesEachSpawnAtItsOwnPlace()
    {
        using TestRun run = CreateTextRun(new TestProject(), yard: "1", field: string.Empty);
        Open(run);
        Spawn(run, BushId, height: 20);
        Spawn(run, BushId, height: 40);
        using Subscription watch = WatchAssets(run);

        run.Files.WriteText("Tests/Bush.prefab", "8");
        run.UpdateUntil(() => HaveSpawnedFollowed(run));

        Assert.Equal([0, 28, 48], GetHeights(run));
    }

    [Fact]
    public void ASpawnedEntityStaysTheSameEntityWhenItsPrefabFileChanges()
    {
        using TestRun run = CreateTextRun(new TestProject(), yard: "1", field: string.Empty);
        Open(run);
        Entity bush = Spawn(run, BushId, height: 20).Single();
        using Subscription watch = WatchAssets(run);

        run.Files.WriteText("Tests/Bush.prefab", "8");
        run.UpdateUntil(() => HaveSpawnedFollowed(run));

        Assert.True(run.Get<World>().Entities.IsAlive(bush));
    }

    [Fact]
    public void ASpawnedEntityThatTheGameMovedStaysThereWhenItsPrefabFileChanges()
    {
        using TestRun run = CreateTextRun(new TestProject(), yard: "1", field: string.Empty);
        Open(run);
        Entity bush = Spawn(run, BushId, height: 20).Single();
        run.Get<World>().Entities.Mutate<Transform>(bush).Position = new Vector3(0, 70, 0);
        using Subscription watch = WatchAssets(run);

        run.Files.WriteText("Tests/Bush.prefab", "8");
        run.UpdateUntil(() => HaveSpawnedFollowed(run));

        Assert.Equal([0, 70], GetHeights(run));
    }

    [Fact]
    public void AFieldOfThePrefabFileReachesASpawnedEntityWhoseOtherFieldTheGameChanged()
    {
        using TestRun run = CreateTextRun(new TestProject(), yard: "1", field: string.Empty);
        Open(run);
        Entity bush = Spawn(run, BushId, height: 20).Single();
        run.Get<World>().Entities.Mutate<Transform>(bush).Scale = new Vector3(2, 2, 2);
        using Subscription watch = WatchAssets(run);

        run.Files.WriteText("Tests/Bush.prefab", "8");
        run.UpdateUntil(() => HaveSpawnedFollowed(run));

        Transform at = run.Get<World>().Entities.Get<Transform>(bush);
        Assert.Equal((28, 2), (at.Position.Y, at.Scale.X));
    }

    [Theory]
    [InlineData(BushId, "Tests/Bush.prefab", "camera 7", true)]
    [InlineData(LampId, "Tests/Lamp.prefab", "2", false)]
    public void ASpawnedEntityTakesTheComponentsOfTheChangedPrefabFile(
        ulong prefab,
        string file,
        string text,
        bool hasCamera
    )
    {
        using TestRun run = CreateTextRun(new TestProject(), yard: string.Empty, field: string.Empty);
        Open(run);
        Spawn(run, prefab, height: 20);
        using Subscription watch = WatchAssets(run);

        run.Files.WriteText(file, text);
        run.UpdateUntil(() => HaveSpawnedFollowed(run));

        Assert.Equal(hasCamera, run.Get<World>().Entities.Has<Camera>(Assert.Single(run.GetEntities())));
    }

    [Theory]
    [InlineData("7", "7 9", new float[] { 27, 29 })]
    [InlineData("7 9", "7", new float[] { 27 })]
    public void AChangeOfThePartsOfAPrefabFileReachesWhereItWasSpawned(string before, string after, float[] heights)
    {
        using TestRun run = CreateTextRun(new TestProject(), yard: string.Empty, field: string.Empty);
        run.Files.WriteText("Tests/Bush.prefab", before);
        Open(run);
        Spawn(run, BushId, height: 20);
        using Subscription watch = WatchAssets(run);

        run.Files.WriteText("Tests/Bush.prefab", after);
        run.UpdateUntil(() => HaveSpawnedFollowed(run));

        Assert.Equal(heights, GetHeights(run));
    }

    [Fact]
    public void AChangeOfThePrefabFileKeepsADestroyedSpawnedEntityAway()
    {
        using TestRun run = CreateTextRun(new TestProject(), yard: string.Empty, field: string.Empty);
        run.Files.WriteText("Tests/Bush.prefab", "7 9");
        Open(run);
        run.Get<World>().Entities.Destroy(Spawn(run, BushId, height: 20)[0]);
        Spawn(run, BushId, height: 40);
        using Subscription watch = WatchAssets(run);

        run.Files.WriteText("Tests/Bush.prefab", "8 10");
        run.UpdateUntil(() => HaveSpawnedFollowed(run));

        Assert.Equal([30, 48, 50], GetHeights(run));
    }

    [Fact]
    public void APrefabFileThatDoesNotReadLeavesTheSpawnedEntities()
    {
        using TestRun run = CreateTextRun(new TestProject(), yard: string.Empty, field: string.Empty);
        Open(run);
        Spawn(run, BushId, height: 20);
        using Subscription watch = WatchAssets(run);

        run.Files.WriteText("Tests/Bush.prefab", "no bush");
        FollowFiles(run);

        Assert.Equal([27], GetHeights(run));
    }

    [Fact]
    public void APrefabFileThatIsDeletedLeavesTheSpawnedEntities()
    {
        using TestRun run = CreateTextRun(new TestProject(), yard: string.Empty, field: string.Empty);
        Open(run);
        Spawn(run, BushId, height: 20);

        run.DeleteAsset("Bush.prefab");
        FollowFiles(run);

        Assert.Equal([27], GetHeights(run));
    }

    [Fact]
    public void APrefabFileThatIsRepairedReachesTheSpawnedEntities()
    {
        using TestRun run = CreateTextRun(new TestProject(), yard: string.Empty, field: string.Empty);
        Open(run);
        Spawn(run, BushId, height: 20);
        using Subscription watch = WatchAssets(run);
        run.Files.WriteText("Tests/Bush.prefab", "no bush");
        FollowFiles(run);

        run.Files.WriteText("Tests/Bush.prefab", "8");
        run.UpdateUntil(() => HaveSpawnedFollowed(run));

        Assert.Equal([28], GetHeights(run));
    }

    [Fact]
    public void AChangeOfThePrefabFileOfThePlayerChangesThePlayer()
    {
        using TestRun run = CreateTextRun(
            new TestProject { Player = new AssetHandle<Prefab>(PlayerId) },
            yard: "5",
            field: string.Empty
        );
        Open(run);
        using Subscription watch = WatchAssets(run);

        run.Files.WriteText("Tests/Player.prefab", "40");
        run.UpdateUntil(() => HaveSpawnedFollowed(run));

        Assert.Equal([9, 9 + 40], GetHeights(run));
    }

    [Fact]
    public void AGlobalSpawnedEntityFollowsItsPrefabFileInTheNextDomain()
    {
        using TestRun run = CreateTextRun(new TestProject(), yard: string.Empty, field: string.Empty);
        Open(run);
        Entity bush = Spawn(run, BushId, height: 20).Single();
        run.Get<World>().Entities.Mutate<Tags>(bush).Add(Tag.Global);
        Open(run, new AssetHandle<Domain>(FieldId));
        using Subscription watch = WatchAssets(run);

        run.Files.WriteText("Tests/Bush.prefab", "8");
        run.UpdateUntil(() => HaveSpawnedFollowed(run));

        Assert.Equal([28], GetHeights(run));
    }

    [Fact]
    public void ASpawnedEntityFollowsItsPrefabFileInTheNextRun()
    {
        using TestRun last = CreateJsonRun(bush: "7");
        Open(last);
        Spawn(last, BushId, height: 20);
        byte[] saved = last.SaveWorld();
        using TestRun run = CreateJsonRun(bush: "7");
        run.RestartWorld(Result.Success(saved));
        using Subscription watch = WatchAssets(run);

        run.Files.WriteText("Tests/Bush.prefab", "8");
        run.UpdateUntil(() => HaveSpawnedFollowed(run));

        Assert.Equal([28], GetHeights(run));
    }

    [Fact]
    public void APrefabFileThatChangedBetweenTwoRunsReachesTheSpawnedEntities()
    {
        using TestRun last = CreateJsonRun(bush: "7");
        Open(last);
        Spawn(last, BushId, height: 20);
        byte[] saved = last.SaveWorld();
        using TestRun run = CreateJsonRun(bush: "8 9");

        run.RestartWorld(Result.Success(saved));

        Assert.Equal([28, 29], GetHeights(run));
    }

    [Fact]
    public void ARestorePointKeepsWhatTheGameChangedInTheSpawnedEntities()
    {
        using TestRun last = CreateJsonRun(bush: "7 9 11");
        Open(last);
        ImmutableArray<Entity> bushes = Spawn(last, BushId, height: 20);
        last.Get<World>().Entities.Destroy(bushes[0]);
        last.Get<World>().Entities.Mutate<Transform>(bushes[1]).Position = new Vector3(0, 70, 0);
        byte[] saved = last.SaveWorld();
        using TestRun run = CreateJsonRun(bush: "7 9 11");

        run.RestartWorld(Result.Success(saved));

        Assert.Equal([31, 70], GetHeights(run));
    }

    [Fact]
    public void ASpawnAfterARestoreIsApartFromTheSpawnsOfTheSave()
    {
        using TestRun last = CreateJsonRun(bush: "7");
        Open(last);
        Spawn(last, BushId, height: 20);
        byte[] saved = last.SaveWorld();
        using TestRun run = CreateJsonRun(bush: "7");
        run.RestartWorld(Result.Success(saved));
        Spawn(run, BushId, height: 40);
        using Subscription watch = WatchAssets(run);

        run.Files.WriteText("Tests/Bush.prefab", "8");
        run.UpdateUntil(() => HaveSpawnedFollowed(run));

        Assert.Equal([28, 48], GetHeights(run));
    }

    [Fact]
    public void ARestoreGoesWithoutTheEntitiesOfASpawnedPrefabThatDoesNotLoad()
    {
        using TestRun last = CreateJsonRun(bush: "7");
        Open(last);
        Spawn(last, BushId, height: 20);
        Spawn(last, LampId, height: 20);
        byte[] saved = last.SaveWorld();
        using TestRun run = CreateJsonRun(bush: "no bush");

        run.RestartWorld(Result.Success(saved));

        Assert.Equal([22], GetHeights(run));
    }

    [Fact]
    public void ARestoreLogsTheSpawnedPrefabThatDoesNotLoad()
    {
        using TestRun last = CreateJsonRun(bush: "7");
        Open(last);
        Spawn(last, BushId, height: 20);
        byte[] saved = last.SaveWorld();
        using TestRun run = CreateJsonRun(bush: "no bush");

        run.RestartWorld(Result.Success(saved));

        Assert.Contains("Tests/Bush.prefab", Assert.Single(run.Logged.Errors), StringComparison.Ordinal);
    }

    [Fact]
    public void ARestoreBringsBackACopyThatTheGameMadeOfASpawnedEntity()
    {
        using TestRun last = CreateJsonRun(bush: "7");
        Open(last);
        World world = last.Get<World>();
        Entity copy = world.Entities.Create(world.Entities.GetComponents(Spawn(last, BushId, height: 20).Single()));
        world.Entities.Mutate<Transform>(copy).Position = new Vector3(0, 70, 0);
        byte[] saved = last.SaveWorld();
        using TestRun run = CreateJsonRun(bush: "7");

        run.RestartWorld(Result.Success(saved));

        Assert.Equal([27, 70], GetHeights(run));
    }

    [Fact]
    public void ASaveHoldsACopyOfASpawnedEntityWhosePrefabIsGone()
    {
        Kept kept = new();
        using TestRun run = CreateSaveRun(kept);
        Open(run);
        World world = run.Get<World>();
        IComponent[] tree = world.Entities.GetComponents(Spawn(run, Scene.TreeId, height: 20)[0]);
        Open(run, new AssetHandle<Domain>(FieldId));
        world.Entities.Create(tree);

        run.SaveWorld();

        Assert.Single(kept.Last.Changes.Made);
    }

    [Fact]
    public void AChangedPrefabFileIsNoErrorWithoutTheEcs()
    {
        using TestRun run = new(Scene.Assets, Scene.Register);
        run.WriteAsset<Prefab>("Tree.prefab", Scene.TreeId, "changed");
        run.CreateNextFrame();

        // The world takes up the change on a worker, and this thread waits for that without a pump. So the rest of the
        // work runs here, before the open that waits for it, and an error of it is logged before the open ends.
        Task pumped = Task.Run(run.Get<World>().Pump, TestContext.Current.CancellationToken);
        SpinWait.SpinUntil(() => pumped.IsCompleted);
        Open(run);

        Assert.Empty(run.Logged.Errors);
    }

    [Fact]
    public void AChangeOfThePrefabFileKeepsADestroyedEntityAway()
    {
        using TestRun run = CreateTextRun(new TestProject(), yard: "4 1", field: string.Empty);
        Open(run);
        World world = run.Get<World>();
        world.Entities.Destroy(
            run.GetEntities().Single(entity => world.Entities.Get<Transform>(entity).Position.Y == 7)
        );
        using Subscription watch = WatchAssets(run);

        run.Files.WriteText("Tests/Bush.prefab", "8");
        run.UpdateUntil(() => HasReopened(run));

        Assert.Equal([0], GetHeights(run));
    }

    [Fact]
    public void ADomainFileThatDoesNotReadLeavesTheOpenWorld()
    {
        using TestRun run = CreateTextRun(new TestProject(), yard: "4", field: string.Empty);
        Open(run);
        using Subscription watch = WatchAssets(run);

        run.Files.WriteText("Tests/Yard.domain", "no domain");
        FollowFiles(run);

        Assert.Equal([7], GetHeights(run));
    }

    [Fact]
    public void ASaveHoldsOnlyThePlacedEntitiesThatChanged()
    {
        Kept kept = new();
        using TestRun run = CreateSaveRun(kept);
        Open(run);
        run.Get<World>().Entities.Mutate<Transform>(run.GetEntities()[0]).Position = new Vector3(5, 0, 0);

        run.SaveWorld();

        Assert.Equal([typeof(Transform)], Assert.Single(kept.Last.Changes.Changed).Value.Set.Keys);
    }

    [Fact]
    public void ASaveHoldsTheComponentsThatWereRemoved()
    {
        Kept kept = new();
        using TestRun run = CreateSaveRun(kept);
        Open(run);
        run.Get<World>().Entities.Remove<Transform>(run.GetEntities()[0]);

        run.SaveWorld();

        Assert.Equal([typeof(Transform)], Assert.Single(kept.Last.Changes.Changed).Value.Removed);
    }

    [Fact]
    public void RestoreGivesAPlacedEntityNoComponentThatWasRemovedBeforeTheSave()
    {
        using TestRun run = CreateSaveRun();
        Open(run);
        World world = run.Get<World>();
        world.Entities.Remove<Transform>(run.GetEntities()[0]);
        byte[] saved = run.SaveWorld();

        Restore(run, saved);

        Assert.Single(run.GetEntities(), entity => !world.Entities.Has<Transform>(entity));
    }

    [Fact]
    public void RestoreSetsTheTimeScaleOfTheSave()
    {
        using TestRun run = CreateSaveRun();
        Open(run);
        World world = run.Get<World>();
        world.TimeScale = 0.5f;
        byte[] saved = run.SaveWorld();
        world.TimeScale = 2;

        Restore(run, saved);

        Assert.Equal(0.5f, world.TimeScale);
    }

    [Fact]
    public void AGemPutsItsStateInTheEntitiesBeforeASave()
    {
        Kept kept = new();
        using TestRun run = CreateRun(
            CreateTree(),
            CreateYard(new Chunk(0, 0, 0, new AssetHandle<Prefab>(Scene.TreeId))),
            gem => gem.Provides<ISaveSerializer>(_ => kept),
            static gem => gem.Provides(static services => new Planter(services.Get<World>()))
        );
        Open(run);

        run.SaveWorld();

        Assert.Equal(new Camera(), Assert.Single(kept.Last.Changes.Made)[typeof(Camera)]);
    }

    [Fact]
    public void AWorldWithoutAnEntityOfAPrefabSaves()
    {
        Kept kept = new();
        using TestRun run = CreateTextRun(
            new TestProject(),
            yard: string.Empty,
            field: string.Empty,
            gem => gem.Provides<ISaveSerializer>(_ => kept)
        );
        AssetHandle<Domain> yard = Open(run);

        run.SaveWorld();

        Assert.Equal([yard], kept.Last.Domains);
    }

    [Fact]
    public void AnEmptyOpenDomainTakesThePrefabThatIsAddedToItsFile()
    {
        using TestRun run = CreateTextRun(new TestProject(), yard: string.Empty, field: string.Empty);
        Open(run);
        using Subscription watch = WatchAssets(run);

        run.Files.WriteText("Tests/Yard.domain", "4");
        run.UpdateUntil(() => HasReopened(run));

        Assert.Equal([7], GetHeights(run));
    }

    [Fact]
    public void SaveFailsWhenNoDomainIsOpen()
    {
        using TestRun run = CreateSaveRun();

        Result<byte[]> saved = Finish(run, run.Get<World>().SerializeAsync(CancellationToken.None));

        Assert.Contains("no domain", saved.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void RestoreOfASaveThatDoesNotReadLeavesTheWorld()
    {
        SlowSerializer serializer = new();
        using TestRun run = CreateSceneRun(gem => gem.Provides<ISaveSerializer>(_ => serializer));
        AssetHandle<Domain> yard = Open(run);

        Restore(run, []);

        Assert.Equal([yard], run.Get<World>().Domains);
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
    private static TestRun CreateRun(Prefab tree, Domain yard, params ReadOnlySpan<Action<GemRegistration>> gems) =>
        new(
            [.. Scene.Assets, new TestAsset("Field.domain", FieldId, nameof(Domain))],
            [
                FakeEcs.Register,
                gem =>
                    gem.Provides(_ => new FixedImporter<Prefab>(".prefab", tree))
                        .Provides(_ => new FixedImporter<Domain>(".domain", yard)),
                .. gems,
            ]
        );

    // A run with the ECS, whose project holds the files of the scene.
    private static TestRun CreateSceneRun(params ReadOnlySpan<Action<GemRegistration>> gems) =>
        new(Scene.Assets, [FakeEcs.Register, Scene.Register, .. gems]);

    // A run that can save, with the tree in one chunk of the yard.
    private static TestRun CreateSaveRun() => CreateSaveRun(new Kept());

    private static TestRun CreateSaveRun(Kept kept) =>
        CreateRun(
            CreateTree(),
            CreateYard(new Chunk(0, 0, 0, new AssetHandle<Prefab>(Scene.TreeId))),
            gem => gem.Provides<ISaveSerializer>(_ => kept)
        );

    // A run whose files are texts. A prefab file holds the height of each part, and a domain file the id of each
    // prefab, all at the origin: 1 is a tree at 0, 4 is a bush at 7, 5 is a spawn at 9, and 7 is a lamp with a
    // camera at 2. The player is at 30.
    private static TestRun CreateTextRun(
        TestProject project,
        string yard,
        string field,
        params ReadOnlySpan<Action<GemRegistration>> gems
    ) =>
        new(
            project with
            {
                LoadingScreen = project.LoadingScreen ?? AssetHandle<Domain>.None,
                Assets =
                [
                    new TestAsset("Tree.prefab", Scene.TreeId, nameof(Prefab), "0"),
                    new TestAsset("Yard.domain", Scene.YardId, nameof(Domain), yard),
                    new TestAsset("Field.domain", FieldId, nameof(Domain), field),
                    new TestAsset("Bush.prefab", BushId, nameof(Prefab), "7"),
                    new TestAsset("Spawn.prefab", SpawnId, nameof(Prefab), "spawn 9"),
                    new TestAsset("Lamp.prefab", LampId, nameof(Prefab), "camera 2"),
                    new TestAsset("Player.prefab", PlayerId, nameof(Prefab), "30"),
                ],
            },
            [
                FakeEcs.Register,
                static gem =>
                    gem.Provides(static _ => new TextImporter<Prefab>(".prefab", ReadPrefab))
                        .Provides(static _ => new TextImporter<Domain>(".domain", ReadDomain)),
                .. gems,
            ]
        );

    // Reads the height of each part of a prefab. The word spawn before the heights tags the parts, and the word camera
    // gives them a camera. A text that starts with the word no fails.
    private static Result<Prefab> ReadPrefab(string text)
    {
        if (text.StartsWith("no", StringComparison.Ordinal))
            return Result.Failure("a word is no height.");

        Tag tag = text.StartsWith("spawn", StringComparison.Ordinal) ? Tag.Spawn : Tag.Static;
        ImmutableArray<IComponent> cameras = text.StartsWith("camera", StringComparison.Ordinal) ? [new Camera()] : [];

        return Result.Success(
            new Prefab
            {
                Parts =
                [
                    .. text.Replace("spawn", string.Empty, StringComparison.Ordinal)
                        .Replace("camera", string.Empty, StringComparison.Ordinal)
                        .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                        .Select(height => new PrefabPart
                        {
                            Components =
                            [
                                .. cameras,
                                CreateTags(tag),
                                new Transform
                                {
                                    Position = new Vector3(0, float.Parse(height, CultureInfo.InvariantCulture), 0),
                                },
                            ],
                        }),
                ],
            }
        );
    }

    // Reads the id of each prefab of a domain. A text that is no id fails.
    private static Result<Domain> ReadDomain(string text)
    {
        string[] words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (!words.All(static word => word.All(char.IsDigit)))
            return Result.Failure("a word is no id.");

        return Result.Success(
            new Domain
            {
                Chunks =
                [
                    .. words.Select(static word => new Chunk(
                        0,
                        0,
                        0,
                        new AssetHandle<Prefab>(ulong.Parse(word, CultureInfo.InvariantCulture))
                    )),
                ],
            }
        );
    }

    // A run that saves as JSON.
    private static TestRun CreateJsonRun(string bush)
    {
        TestRun run = CreateTextRun(
            new TestProject { EntryPoint = new AssetHandle<Domain>(Scene.YardId) },
            yard: string.Empty,
            field: string.Empty,
            static gem => gem.Provides<ISaveSerializer>(static services => new JsonSaves(services.Get<JsonFormat>()))
        );
        run.Files.WriteText("Tests/Bush.prefab", bush);

        return run;
    }

    // Spawns the prefab at the height, and gives its entities.
    private static ImmutableArray<Entity> Spawn(TestRun run, ulong prefab, float height) =>
        Finish(
            run,
            run.Get<World>()
                .SpawnAsync(
                    new AssetHandle<Prefab>(prefab),
                    new Transform { Position = new Vector3(0, height, 0) },
                    null,
                    CancellationToken.None
                )
        ).Value;

    // Tells the assets of each file of the project that changes, as a gem that watches the files does.
    private static Subscription WatchAssets(TestRun run)
    {
        Assets assets = run.Get<Assets>();

        return run.Files.Watch(TestRun.ProjectFolder, file => assets.Reload([file])).Value;
    }

    private static bool HasReopened(TestRun run) =>
        run.Logged.Messages.Any(static line => line.Contains("again", StringComparison.Ordinal));

    private static bool HaveSpawnedFollowed(TestRun run) =>
        run.Logged.Messages.Any(static line => line.Contains("spawned entities follow", StringComparison.Ordinal));

    // The height of each entity of the world, from the lowest.
    private static ImmutableArray<float> GetHeights(TestRun run) =>
        [.. run.GetEntities().Select(entity => run.Get<World>().Entities.Get<Transform>(entity).Position.Y).Order()];

    private static Tags CreateTags(Tag tag)
    {
        Tags tags = default;
        tags.Add(tag);

        return tags;
    }

    // Opens the yard, and runs the frames of the world until it is open.
    private static AssetHandle<Domain> Open(TestRun run) => Open(run, new AssetHandle<Domain>(Scene.YardId));

    private static AssetHandle<Domain> Open(TestRun run, AssetHandle<Domain> yard)
    {
        Finish(run, run.Get<World>().OpenAsync(yard, null, CancellationToken.None));

        return yard;
    }

    private static void Restore(TestRun run, byte[] saved) =>
        Finish(run, run.Get<World>().DeserializeAsync(saved, null, CancellationToken.None));

    // Runs the frames of the world until a flush ends. A flush that failed fails the test here.
    private static void Flush(TestRun run)
    {
        Task flush = run.Get<World>().FlushAsync(CancellationToken.None);
        run.UpdateUntil(() => flush.IsCompleted);
        if (!flush.IsCompletedSuccessfully)
            throw new InvalidOperationException("The flush failed.", flush.Exception);
    }

    // Runs frames until the world has followed the files that changed, also when it could not. The world takes up a
    // change in the frame after the one that brings it, and a flush waits for that work.
    private static void FollowFiles(TestRun run)
    {
        int frames = 0;
        run.UpdateUntil(() => frames++ == 2);
        Flush(run);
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

        public SaveData Last => _saves[^1];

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

    // Keeps what the world shows while a domain gets ready, and again when it arrived.
    private sealed class Screen : IHookIntoDomainLoading
    {
        public Func<ImmutableArray<float>> Look { get; set; } = static () => [];

        public List<ImmutableArray<float>> Seen { get; } = [];

        public Task OnDomainLoadingAsync(ImmutableArray<ImmutableArray<IComponent>> entities, CancellationToken cancel)
        {
            Seen.Add(Look());

            return Task.CompletedTask;
        }

        public Task OnDomainArrivedAsync(CancellationToken cancel)
        {
            Seen.Add(Look());

            return Task.CompletedTask;
        }
    }

    // Keeps each time that the world is hidden and shown, as a gem that fades it does.
    private sealed class Cover(List<string> steps) : IHookIntoDomainLoading
    {
        public Task OnWorldHidingAsync(bool isAtOnce, CancellationToken cancel)
        {
            steps.Add(isAtOnce ? "Hide at once" : "Hide");

            return Task.CompletedTask;
        }

        public Task OnWorldShowingAsync(CancellationToken cancel)
        {
            steps.Add("Show");

            return Task.CompletedTask;
        }
    }

    private sealed class Thrower : IHookIntoDomainLoading
    {
        public Task OnDomainLoadingAsync(
            ImmutableArray<ImmutableArray<IComponent>> entities,
            CancellationToken cancel
        ) => throw new InvalidOperationException("no soil");
    }

    private sealed class Restless : IHookIntoDomainLoading
    {
        public Task OnDomainArrivedAsync(CancellationToken cancel) => Task.Delay(Timeout.Infinite, cancel);
    }

    // Makes an entity with a camera at each save.
    private sealed class Planter(World world) : IHookIntoWorldSave
    {
        public void OnWorldSaving() => world.Entities.Create([new Camera()]);
    }
}
