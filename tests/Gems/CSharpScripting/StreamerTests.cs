using System.Linq;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Files;
using Magic.Media;
using Magic.Resources.Components;
using Magic.Scripting;
using Magic.Testing;
using Magic.Utils;
using Magic.Worlds;
using Xunit;

namespace Magic.CSharpScripting.Tests;

/// <summary>
/// The scripts of the entities of a world: when a copy starts, runs, takes new values and stops.
/// </summary>
/// <remarks>
/// Each test has a stage: a run with the ECS gem, this gem and one script asset that is loaded. The copies that the
/// asset makes are those that the test gives, in that order.
/// </remarks>
[Collection<ArchWorlds>]
public sealed partial class StreamerTests
{
    [Fact]
    public void AScriptOfAnEntityStartsOnceItsAssetLoaded()
    {
        Counter counter = new();
        using Stage stage = new(counter);

        Entity entity = stage.Attach();

        Assert.Equal(entity, counter.Owner);
    }

    [Fact]
    public void AScriptStartsWithTheValuesOfItsSlot()
    {
        Counter counter = new();
        using Stage stage = new(counter);

        stage.Attach(stage.CreateValues("""{ "step": 3 }"""));

        Assert.Equal(3, counter.StepAtStart);
    }

    [Fact]
    public void ACopyFromASaveStartsWithTheStateThatTheSaveKept()
    {
        Counter counter = new();
        using Stage stage = new(counter);
        ScriptContainer saved = default;
        saved.Add(stage.Script);
        saved.Keep(
            stage.Script,
            stage.World.ScriptValueSets.Add([KeyValuePair.Create("step", JsonElement.Parse("9"))])
        );
        stage.World.Entities.Create([saved]);

        stage.RunFrames(2);

        Assert.Equal(9, counter.StepAtStart);
    }

    [Fact]
    public void ABehaviorRunsInTheUpdate()
    {
        Counter counter = new();
        using Stage stage = new(counter);
        stage.Attach();
        int before = counter.Updates;

        stage.Run.Update(stage.Run.CreateNextFrame());

        Assert.Equal(before + 1, counter.Updates);
    }

    [Fact]
    public void ABehaviorRunsInTheFixedStep()
    {
        Counter counter = new();
        using Stage stage = new(counter);
        stage.Attach();

        stage.Run.FixedUpdate(stage.Run.CreateNextFrame());

        Assert.Equal(1, counter.FixedUpdates);
    }

    [Fact]
    public void ABehaviorRunsInTheLateUpdate()
    {
        Counter counter = new();
        using Stage stage = new(counter);
        stage.Attach();
        int before = counter.LateUpdates;

        stage.Run.LateUpdate(stage.Run.CreateNextFrame());

        Assert.Equal(before + 1, counter.LateUpdates);
    }

    [Fact]
    public void ASystemRunsInTheUpdate()
    {
        Sweeper sweeper = new();
        using Stage stage = new(sweeper);
        stage.Attach();
        int before = sweeper.Runs;

        stage.Run.Update(stage.Run.CreateNextFrame());

        Assert.Equal(before + 1, sweeper.Runs);
    }

    [Fact]
    public void ASystemThatThrowsStaysOnItsEntity()
    {
        using Stage stage = new(new Sweeper { Throws = true });

        Entity entity = stage.Attach();

        Assert.True(stage.HasScript(entity));
    }

    [Fact]
    public void AScriptStopsWhenItsEntityIsDestroyed()
    {
        Counter counter = new();
        using Stage stage = new(counter);
        Entity entity = stage.Attach();
        stage.World.Entities.Destroy(entity);

        stage.RunFrames(1);

        Assert.Equal(1, counter.Stops);
    }

    [Fact]
    public void AScriptStopsWhenItsHandleIsTakenOffTheEntity()
    {
        Counter counter = new();
        using Stage stage = new(counter);
        Entity entity = stage.Attach();
        stage.World.Entities.Mutate<ScriptContainer>(entity).Remove(stage.Script);

        stage.RunFrames(1);

        Assert.Equal(1, counter.Stops);
    }

    [Fact]
    public void EachScriptStopsWhenTheRunEnds()
    {
        Counter first = new();
        Counter second = new();
        using Stage stage = new(first, second);
        stage.Attach();
        stage.Attach();

        stage.Dispose();

        Assert.Equal((1, 1), (first.Stops, second.Stops));
    }

    [Fact]
    public void AScriptWhoseStopThrowsDoesNotHoldUpTheOthers()
    {
        Counter first = new() { OnStop = static () => throw new FormatException("The script cannot stop.") };
        Counter second = new();
        using Stage stage = new(first, second);
        stage.Attach();
        stage.Attach();

        stage.Dispose();

        Assert.Equal(1, second.Stops);
    }

    [Fact]
    public void AChangedScriptAssetStopsItsCopiesFromTheLastToTheFirst()
    {
        List<string> stopped = [];
        using Stage stage = new(
            new Counter { OnStop = () => stopped.Add("first") },
            new Counter { OnStop = () => stopped.Add("second") }
        );
        stage.Attach();
        stage.Attach();
        stage.ChangeScript();

        stage.RunFrames(1);

        Assert.Equal(["second", "first"], stopped);
    }

    [Fact]
    public void AChangedScriptAssetStartsANewCopyOnItsEntities()
    {
        Counter next = new();
        using Stage stage = new(new Counter(), next);
        Entity entity = stage.Attach();
        stage.ChangeScript();

        stage.Run.UpdateUntil(() => next.Updates > 0);

        Assert.Equal(entity, next.Owner);
    }

    [Fact]
    public void AChangedScriptAssetKeepsTheStateOfItsCopies()
    {
        Counter counter = new();
        Counter next = new();
        using Stage stage = new(counter, next);
        stage.Attach();
        counter.Step = 9;
        stage.ChangeScript();

        stage.Run.UpdateUntil(() => next.Starts > 0);

        Assert.Equal(9, next.StepAtStart);
    }

    [Fact]
    public void NewValuesThatComeWithAChangedScriptAssetReachTheNewCopy()
    {
        Counter next = new();
        using Stage stage = new(new Counter(), next);
        Entity entity = stage.Attach();
        stage.SetValues(entity, """{ "step": 7 }""");
        stage.ChangeScript();

        stage.Run.UpdateUntil(() => next.Starts > 0);

        Assert.Equal(7, next.StepAtStart);
    }

    [Fact]
    public void ACopyThatRefusesNewValuesAsItsScriptAssetChangesStopsOneTime()
    {
        Counter counter = new();
        using Stage stage = new(counter);
        Entity entity = stage.Attach();
        stage.SetValues(entity, """{ "step": -1 }""");
        stage.ChangeScript();

        stage.RunFrames(3);

        Assert.Equal(1, counter.Stops);
    }

    [Fact]
    public void NewValuesInTheSlotReachTheCopyThatRuns()
    {
        Counter counter = new();
        using Stage stage = new(counter);
        Entity entity = stage.Attach();
        stage.SetValues(entity, """{ "step": 7 }""");

        stage.RunFrames(1);

        Assert.Equal((7, 0), (counter.Step, counter.Stops));
    }

    [Fact]
    public void NewValuesInThePrefabFileReachTheScriptThatRuns()
    {
        Counter counter = new();
        Counter next = new();
        using TestRun run = CreateWorldRun("""[{ "id": 1, "step": 3 }]""", counter, next);
        run.StartWorld();
        run.UpdateUntil(() => counter.Starts > 0);
        run.WriteAsset<Prefab>("Post.prefab", 2, """[{ "id": 1, "step": 7 }]""");

        run.UpdateUntil(() => next.Starts > 0);

        Assert.Equal(7, next.StepAtStart);
    }

    [Fact]
    public void AValueThatIsAddedToThePrefabFileReachesTheScriptThatRuns()
    {
        Counter counter = new();
        Counter next = new();
        using TestRun run = CreateWorldRun("""[{ "id": 1 }]""", counter, next);
        run.StartWorld();
        run.UpdateUntil(() => counter.Starts > 0);
        run.WriteAsset<Prefab>("Post.prefab", 2, """[{ "id": 1, "step": 7 }]""");

        run.UpdateUntil(() => next.Starts > 0);

        Assert.Equal(7, next.StepAtStart);
    }

    [Fact]
    public void AValueThatThePrefabFileLosesGoesBackToItsDefault()
    {
        Counter counter = new();
        Counter next = new();
        using TestRun run = CreateWorldRun("""[{ "id": 1, "step": 3 }]""", counter, next);
        run.StartWorld();
        run.UpdateUntil(() => counter.Starts > 0);
        run.WriteAsset<Prefab>("Post.prefab", 2, """[{ "id": 1 }]""");

        run.UpdateUntil(() => next.Starts > 0);

        Assert.Equal(0, next.StepAtStart);
    }

    [Fact]
    public void AChangeOfThePrefabFileKeepsAScriptValueThatTheScriptChanged()
    {
        Counter counter = new();
        Counter next = new();
        using TestRun run = CreateWorldRun("""[{ "id": 1, "step": 3 }]""", counter, next);
        run.StartWorld();
        run.UpdateUntil(() => counter.Starts > 0);
        counter.Step = 9;
        run.WriteAsset<Prefab>("Post.prefab", 2, """[{ "id": 1, "step": 7 }]""");

        run.UpdateUntil(() => next.Starts > 0);

        Assert.Equal(9, next.StepAtStart);
    }

    [Fact]
    public void APrefabFileThatStatesAPartOfAScriptValueReachesTheScriptThatRuns()
    {
        Walker walker = new();
        Walker next = new();
        using TestRun run = CreateWorldRun("""[{ "id": 1, "offset": { "y": 1 } }]""", walker, next);
        run.StartWorld();
        run.UpdateUntil(() => walker.Starts > 0);
        run.WriteAsset<Prefab>("Post.prefab", 2, """[{ "id": 1, "offset": { "y": 2 } }]""");

        run.UpdateUntil(() => next.Starts > 0);

        Assert.Equal(new Vector3(0, 2, 0), next.Offset);
    }

    [Fact]
    public void APrefabFileWithMoreDigitsThanAScriptValueHoldsReachesTheScriptThatRuns()
    {
        Walker walker = new();
        Walker next = new();
        using TestRun run = CreateWorldRun("""[{ "id": 1, "angle": 1.0471975512 }]""", walker, next);
        run.StartWorld();
        run.UpdateUntil(() => walker.Starts > 0);
        run.WriteAsset<Prefab>("Post.prefab", 2, """[{ "id": 1, "angle": 2 }]""");

        run.UpdateUntil(() => next.Starts > 0);

        Assert.Equal(2, next.Angle);
    }

    [Theory]
    [InlineData("[]", false, false)]
    [InlineData("""[{ "id": 1, "step": 3 }, { "id": 9 }]""", true, true)]
    public void AnEntityWithAScriptThatRunsTakesTheScriptsOfTheChangedPrefabFile(string file, bool first, bool added)
    {
        Counter counter = new();
        using TestRun run = CreateWorldRun("""[{ "id": 1, "step": 3 }]""", counter, new Counter());
        run.StartWorld();
        run.UpdateUntil(() => counter.Starts > 0);
        run.WriteAsset<Prefab>("Post.prefab", 2, file);

        run.UpdateUntil(() => counter.Stops > 0);

        ScriptContainer scripts = run.Get<World>().Entities.Get<ScriptContainer>(Assert.Single(run.GetEntities()));
        Assert.Equal(
            (first, added),
            (scripts.Has(new AssetHandle<Script>(1)), scripts.Has(new AssetHandle<Script>(9)))
        );
    }

    [Theory]
    [InlineData("""[{ "id": 1, "step": 7 }]""", 7)]
    [InlineData("""[{ "id": 1 }]""", 0)]
    public void TheScriptValuesOfThePrefabFileReachTheScriptOfASpawnedEntity(string file, int step)
    {
        Counter counter = new();
        Counter next = new();
        using TestRun run = CreateWorldRun("[]", counter, next);
        run.StartWorld();
        run.WriteAsset<Prefab>("Sign.prefab", 5, """[{ "id": 1, "step": 3 }]""");
        Task spawn = run.Get<World>()
            .SpawnAsync(new AssetHandle<Prefab>(5), new Transform(), null, CancellationToken.None);
        run.UpdateUntil(() => spawn.IsCompleted && counter.Starts > 0);
        run.WriteAsset<Prefab>("Sign.prefab", 5, file);

        run.UpdateUntil(() => next.Starts > 0);

        Assert.Equal(step, next.StepAtStart);
    }

    [Fact]
    public void AScriptOfASpawnedEntityRunsOnWhenAnotherPartOfThePrefabFileChanges()
    {
        Counter counter = new();
        using TestRun run = CreateWorldRun("[]", counter);
        run.StartWorld();
        run.WriteAsset<Prefab>("Sign.prefab", 5, """[{ "id": 1, "step": 3 }]""");
        Task spawn = run.Get<World>()
            .SpawnAsync(new AssetHandle<Prefab>(5), new Transform(), null, CancellationToken.None);
        run.UpdateUntil(() => spawn.IsCompleted && counter.Starts > 0);
        run.WriteAsset<Prefab>("Sign.prefab", 5, """[{ "id": 1, "step": 3 } ]""");

        run.UpdateUntil(() =>
            run.Logged.Messages.Any(static line => line.Contains("spawned entities follow", StringComparison.Ordinal))
        );
        run.Update(run.CreateNextFrame());

        Assert.Equal(0, counter.Stops);
    }

    [Fact]
    public void ASpawnedEntityThatTheGameTookAScriptOffStaysTheSameEntityWhenItsPrefabFileChanges()
    {
        Counter first = new();
        Counter second = new();
        using TestRun run = CreateWorldRun("[]", first, second);
        SpawnSign(run, """[{ "id": 1, "step": 3 }, { "id": 8 }]""", () => first.Starts + second.Starts == 2);
        Entity sign = first.Owner;
        run.Get<World>().Entities.Mutate<ScriptContainer>(sign).Remove(new AssetHandle<Script>(1));

        ChangeSign(run, """[{ "id": 1, "step": 7 }, { "id": 8 }]""");

        Assert.True(run.Get<World>().Entities.IsAlive(sign));
    }

    [Fact]
    public void TheOtherScriptRunsOnWhenThePrefabFileChangesAfterTheGameTookAScriptOff()
    {
        Counter first = new();
        Counter second = new();
        using TestRun run = CreateWorldRun("[]", first, second);
        SpawnSign(run, """[{ "id": 1, "step": 3 }, { "id": 8 }]""", () => first.Starts + second.Starts == 2);
        run.Get<World>().Entities.Mutate<ScriptContainer>(first.Owner).Remove(new AssetHandle<Script>(1));

        ChangeSign(run, """[{ "id": 1, "step": 7 }, { "id": 8 }]""");

        // The two scripts load at the same time, so either copy can be the one that the game took off. Only it stops.
        Assert.Equal(1, first.Stops + second.Stops);
    }

    [Fact]
    public void TheOtherScriptTakesTheValuesOfThePrefabFileAfterTheGameTookAScriptOff()
    {
        Counter first = new();
        Counter second = new();
        Counter next = new();
        using TestRun run = CreateWorldRun("[]", first, second, next);
        SpawnSign(run, """[{ "id": 1 }, { "id": 8, "step": 3 }]""", () => first.Starts + second.Starts == 2);
        run.Get<World>().Entities.Mutate<ScriptContainer>(first.Owner).Remove(new AssetHandle<Script>(1));
        run.WriteAsset<Prefab>("Sign.prefab", 5, """[{ "id": 1 }, { "id": 8, "step": 7 }]""");

        run.UpdateUntil(() => next.Starts > 0);

        Assert.Equal(7, next.StepAtStart);
    }

    [Fact]
    public void AScriptThatThePrefabFileGainsGoesIntoTheSlotThatTheGameFreed()
    {
        Counter first = new();
        Counter second = new();
        using TestRun run = CreateWorldRun("[]", first, second, new Counter());
        SpawnSign(run, """[{ "id": 1 }, { "id": 8 }]""", () => first.Starts + second.Starts == 2);
        run.Get<World>().Entities.Mutate<ScriptContainer>(first.Owner).Remove(new AssetHandle<Script>(1));

        ChangeSign(run, """[{ "id": 1 }, { "id": 8 }, { "id": 9 }]""");

        ScriptContainer scripts = run.GetEntities()
            .Select(entity => run.Get<World>().Entities.Get<ScriptContainer>(entity))
            .Single(static held => held.Has(new AssetHandle<Script>(8)));
        Assert.Equal((9ul, 8ul), (scripts[0].Script.Id, scripts[1].Script.Id));
    }

    [Fact]
    public void AScriptThatRefusesNewValuesStaysOnItsEntity()
    {
        using Stage stage = new(new Counter());
        Entity entity = stage.Attach();
        stage.SetValues(entity, """{ "step": -1 }""");

        stage.RunFrames(1);

        Assert.True(stage.HasScript(entity));
    }

    [Fact]
    public void AScriptThatThrowsInTheUpdateStops()
    {
        Counter counter = new() { ThrowsInUpdate = true };
        using Stage stage = new(counter);

        stage.Attach();

        Assert.Equal(1, counter.Stops);
    }

    [Fact]
    public void AScriptThatThrowsInTheUpdateStaysOnItsEntity()
    {
        using Stage stage = new(new Counter { ThrowsInUpdate = true });

        Entity entity = stage.Attach();

        Assert.True(stage.HasScript(entity));
    }

    [Fact]
    public void AScriptThatThrowsAsItStartsStaysOnItsEntity()
    {
        using Stage stage = new(CreateUnstartable());

        Entity entity = stage.Attach();

        Assert.True(stage.HasScript(entity));
    }

    [Fact]
    public void AScriptThatThrowsAsItStartsStops()
    {
        Counter counter = CreateUnstartable();
        using Stage stage = new(counter);

        stage.Attach();

        Assert.Equal(1, counter.Stops);
    }

    [Fact]
    public void AScriptThatRefusesTheValuesOfItsSlotStops()
    {
        Counter counter = new();
        using Stage stage = new(counter);

        stage.Attach(stage.CreateValues("""{ "step": -1 }"""));

        Assert.Equal(1, counter.Stops);
    }

    [Fact]
    public void AScriptWhoseConstructorThrowsStaysOnItsEntity()
    {
        using Stage stage = new(new Queue<Func<IScript>>([CreateBroken]));

        Entity entity = stage.Attach();

        Assert.True(stage.HasScript(entity));
    }

    [Fact]
    public void AScriptWhoseConstructorThrowsIsLoggedWithTheReason()
    {
        using Stage stage = new(new Queue<Func<IScript>>([CreateBroken]));

        stage.Attach();

        Assert.Contains("cannot be made", Assert.Single(stage.Run.Logged.Errors), StringComparison.Ordinal);
    }

    [Fact]
    public void AScriptWhoseEntityTheOneBeforeItDestroyedDoesNotStart()
    {
        Entity second = default;
        Counter next = new();
        using Stage stage = new(new Counter(), new Counter { OnStart = world => world.Entities.Destroy(second) }, next);
        stage.Attach();
        stage.Place();
        second = stage.Place();

        stage.RunFrames(1);

        Assert.Equal(0, next.Starts);
    }

    [Fact]
    public void AScriptThatDoesNotLoadIsLoggedOneTime()
    {
        using Stage stage = new();
        stage.Place(new AssetHandle<Script>(99));

        stage.RunFrames(3);

        Assert.Single(stage.Run.Logged.Messages, line => line.Contains("runs nowhere", StringComparison.Ordinal));
    }

    [Fact]
    public void AScriptThatDoesNotLoadStaysOnItsEntity()
    {
        using Stage stage = new();
        AssetHandle<Script> missing = new(99);
        Entity entity = stage.Place(missing);

        stage.RunFrames(3);

        Assert.True(stage.World.Entities.Get<ScriptContainer>(entity).Has(missing));
    }

    [Fact]
    public void AChangedScriptAssetThatNoLongerLoadsStaysOnItsEntity()
    {
        using Stage stage = new(new Counter());
        Entity entity = stage.Attach();
        stage.Run.DeleteAsset("Counter.script");

        // The load of a file that is gone fails at once, so the frame that logs the error also keeps the failed load.
        stage.Run.UpdateUntil(() => stage.Run.Logged.Errors.Count > 0);
        stage.RunFrames(3);

        Assert.True(stage.HasScript(entity));
    }

    [Fact]
    public void NoScriptStartsWhileTheWorldLoads()
    {
        Counter counter = new();
        using Stage stage = new(counter);
        AssetHandle<Domain> yard = stage.Run.WriteAsset<Domain>("Yard.domain", 2, string.Empty);
        _ = stage.World.OpenAsync(yard, null, CancellationToken.None);
        stage.Run.UpdateUntil(() => stage.Run.Get<EndlessLoad>().IsWaitedFor);
        stage.Place();

        stage.RunFrames(3);

        Assert.Equal(0, counter.Starts);
    }

    [Fact]
    public void ASaveKeepsTheStateOfACopyInItsSlot()
    {
        Counter counter = new();
        using Stage stage = new(counter);
        Entity entity = stage.Attach();
        counter.Step = 9;

        stage.Run.Get<Streamer>().OnWorldSaving();

        ScriptSlot slot = stage.World.Entities.Get<ScriptContainer>(entity)[0];
        KeyValuePair<string, JsonElement> kept = stage.World.ScriptValueSets.Get(slot.Values).Single();
        Assert.Equal((true, "step", 9), (slot.IsStarted, kept.Key, kept.Value.GetInt32()));
    }

    [Fact]
    public void ASaveKeepsNewValuesThatTheCopyHasNotTakenUpYet()
    {
        using Stage stage = new(new Counter());
        Entity entity = stage.Attach();
        stage.SetValues(entity, """{ "step": 7 }""");

        stage.Run.Get<Streamer>().OnWorldSaving();

        ScriptSlot slot = stage.World.Entities.Get<ScriptContainer>(entity)[0];
        Assert.Equal(7, stage.World.ScriptValueSets.Get(slot.Values).Single().Value.GetInt32());
    }

    [Fact]
    public void ACopyThatRefusesNewValuesInASaveStopsOneTime()
    {
        Counter counter = new();
        using Stage stage = new(counter);
        Entity entity = stage.Attach();
        stage.SetValues(entity, """{ "step": -1 }""");

        stage.Run.Get<Streamer>().OnWorldSaving();
        stage.RunFrames(1);

        Assert.Equal(1, counter.Stops);
    }

    [Fact]
    public void ABehaviorFarFromTheCameraRunsLessOften()
    {
        Counter counter = new();
        using Stage stage = new(counter);
        stage.PlaceFarFromTheCamera(stage.Attach(), intervalFrames: 10);
        stage.RunFrames(1);
        int before = counter.Updates;

        stage.RunFrames(10);

        Assert.Equal(before + 1, counter.Updates);
    }

    [Fact]
    public void ABehaviorOfAGlobalEntityRunsEachFrameHoweverFarItIs()
    {
        Counter counter = new();
        using Stage stage = new(counter);
        Entity entity = stage.Attach();
        stage.PlaceFarFromTheCamera(entity, intervalFrames: 10);
        Tags tags = default;
        tags.Add(Tag.Global);
        stage.World.Entities.Set(entity, tags);
        int before = counter.Updates;

        stage.RunFrames(10);

        Assert.Equal(before + 10, counter.Updates);
    }

    [Fact]
    public void ABehaviorThatRunsLessOftenGetsTheTimeSinceItsLastCall()
    {
        Counter counter = new();
        using Stage stage = new(counter);
        stage.PlaceFarFromTheCamera(stage.Attach(), intervalFrames: 10);

        stage.RunFrames(30, deltaSec: 0.5);

        Assert.Equal(5, counter.LastUpdateDeltaSec, 6);
    }

    [Fact]
    public void AScriptThatThrewAsItStartedStartsAgainWhenItsAssetChanges()
    {
        Counter repaired = new();
        using Stage stage = new(CreateUnstartable(), repaired);
        stage.Attach();
        stage.ChangeScript();

        stage.Run.UpdateUntil(() => repaired.Starts > 0);

        Assert.Equal(1, repaired.Starts);
    }

    [Fact]
    public void AScriptThatThrewInTheUpdateRunsAgainWhenItsAssetChanges()
    {
        Counter repaired = new();
        using Stage stage = new(new Counter { ThrowsInUpdate = true }, repaired);
        stage.Attach();
        stage.ChangeScript();

        stage.Run.UpdateUntil(() => repaired.Updates > 0);

        Assert.Equal(1, repaired.Starts);
    }

    [Fact]
    public void AScriptThatThrewAsItStartedStartsAgainAfterARestart()
    {
        Counter broken = CreateUnstartable();
        TestRun last = CreateWorldRun("""[{ "id": 1, "step": 3 }]""", broken);
        last.StartWorld();
        last.UpdateUntil(() => broken.Starts > 0);
        byte[] saved = last.SaveWorld();
        last.Dispose();
        Counter repaired = new();
        using TestRun run = CreateWorldRun("""[{ "id": 1, "step": 3 }]""", repaired);
        run.RestartWorld(Result.Success(saved));

        run.UpdateUntil(() => repaired.Starts > 0);

        Assert.Equal(3, repaired.StepAtStart);
    }

    [Fact]
    public void AScriptThatThrewAsItStartedGetsNoHook()
    {
        Counter counter = CreateUnstartable();
        using Stage stage = new(counter);

        stage.Attach();

        Assert.Equal((0, 0), (counter.Updates, counter.LateUpdates));
    }

    [Fact]
    public void AScriptThatThrewInTheUpdateGetsNoMoreHooks()
    {
        Counter counter = new() { ThrowsInUpdate = true };
        using Stage stage = new(counter);
        stage.Attach();

        stage.RunFrames(5);

        Assert.Equal((1, 0), (counter.Updates, counter.LateUpdates));
    }

    [Fact]
    public void AScriptThatThrewAsItStartedIsLoggedOneTime()
    {
        using Stage stage = new(CreateUnstartable());
        stage.Attach();

        stage.RunFrames(5);

        Assert.Contains("cannot start", Assert.Single(stage.Run.Logged.Errors), StringComparison.Ordinal);
    }

    [Fact]
    public void AScriptThatRefusesNewValuesStops()
    {
        Counter counter = new();
        using Stage stage = new(counter);
        Entity entity = stage.Attach();
        stage.SetValues(entity, """{ "step": -1 }""");

        stage.RunFrames(1);

        Assert.Equal(1, counter.Stops);
    }

    [Fact]
    public void AScriptThatRefusedItsValuesStartsAgainWithNewOnes()
    {
        Counter next = new();
        using Stage stage = new(new Counter(), next);
        Entity entity = stage.Attach(stage.CreateValues("""{ "step": -1 }"""));
        stage.SetValues(entity, """{ "step": 7 }""");

        stage.RunFrames(1);

        Assert.Equal(7, next.StepAtStart);
    }

    [Fact]
    public void AScriptThatThrewAsItStartedIsTriedOneTime()
    {
        Counter next = new();
        using Stage stage = new(CreateUnstartable(), next);
        stage.Attach();

        stage.RunFrames(5);

        Assert.Equal(0, next.Starts);
    }

    // A run that can save, whose first domain places one entity. The prefab file holds the scripts of that entity.
    private static TestRun CreateWorldRun(string scripts, params IEnumerable<IScript> copies)
    {
        Queue<Func<IScript>> creates = new(copies.Select(static copy => (Func<IScript>)(() => copy)));

        return new TestRun(
            new TestProject
            {
                EntryPoint = new AssetHandle<Domain>(3),
                LoadingScreen = AssetHandle<Domain>.None,
                Assets =
                [
                    new TestAsset("Counter.script", 1, nameof(Script)),
                    new TestAsset("Post.prefab", 2, nameof(Prefab), scripts),
                    new TestAsset("Yard.domain", 3, nameof(Domain)),
                ],
            },
            ArchEcs.Registration.Register,
            Registration.Register,
            gem =>
                gem.Json(StreamerTestsJson.Default)
                    .Provides(_ => new FixedImporter<Script>(".script", new ScriptOfCopies(creates)))
                    .Provides(_ => new FixedImporter<Domain>(
                        ".domain",
                        new Domain { Chunks = [new Chunk(0, 0, 0, new AssetHandle<Prefab>(2))] }
                    ))
                    .Provides(static services => new TextImporter<Prefab>(
                        ".prefab",
                        text => ReadPost(services.Get<JsonFormat>(), text)
                    ))
                    .Provides<ISaveSerializer>(static services => new JsonSaves(services.Get<JsonFormat>()))
        );
    }

    // Opens the world of a run of CreateWorldRun and spawns the entity of a sign, whose file holds scripts, among them
    // a second script asset with the id 8. It returns once hasStarted.
    private static void SpawnSign(TestRun run, string scripts, Func<bool> hasStarted)
    {
        run.StartWorld();
        run.WriteAsset<Script>("Other.script", 8, string.Empty);
        run.WriteAsset<Prefab>("Sign.prefab", 5, scripts);
        Task spawn = run.Get<World>()
            .SpawnAsync(new AssetHandle<Prefab>(5), new Transform(), null, CancellationToken.None);
        run.UpdateUntil(() => spawn.IsCompleted && hasStarted());
    }

    // Writes the file of the sign, and runs until its entity followed and the scripts saw a frame after that.
    private static void ChangeSign(TestRun run, string scripts)
    {
        run.WriteAsset<Prefab>("Sign.prefab", 5, scripts);
        run.UpdateUntil(() =>
            run.Logged.Messages.Any(static line => line.Contains("spawned entities follow", StringComparison.Ordinal))
        );
        run.Update(run.CreateNextFrame());
    }

    // Reads a prefab of one entity, whose scripts are the JSON of the file.
    private static Result<Prefab> ReadPost(JsonFormat json, string text)
    {
        Result<ScriptContainer> scripts = json.Read<ScriptContainer>(Encoding.UTF8.GetBytes(text));

        return scripts.Ok
            ? Result.Success(new Prefab { Parts = [new PrefabPart { Components = [scripts.Value] }] })
            : Result.Failure(scripts.Error);
    }

    private static Counter CreateUnstartable() =>
        new() { OnStart = static _ => throw new FormatException("The script cannot start.") };

    private static IScript CreateBroken() => throw new FormatException("The script cannot be made.");

    // A run with the ECS, the streamer and one script asset that makes the copies of the test. It holds what loaded of
    // the asset, as the assets hold it weakly, so the streamer finds it loaded.
    private sealed class Stage : Disposable
    {
        private readonly Result<Script> _loaded;

        public Stage(params IReadOnlyList<IScript> copies)
            : this(new Queue<Func<IScript>>(copies.Select(static copy => (Func<IScript>)(() => copy)))) { }

        // The asset makes each copy with the next of creates.
        public Stage(Queue<Func<IScript>> creates)
        {
            Run = new TestRun(
                ArchEcs.Registration.Register,
                Registration.Register,
                gem =>
                    gem.Json(StreamerTestsJson.Default)
                        .Provides(_ => new FixedImporter<Script>(".script", new ScriptOfCopies(creates)))
                        .Provides(_ => new FixedImporter<Domain>(".domain", new Domain()))
                        .Provides(_ => new EndlessLoad())
            );
            Track(Run);
            Script = Run.WriteAsset<Script>("Counter.script", 1, string.Empty);
            _loaded = Run.Wait(Run.Get<Assets>().LoadAsync(Script, null, CancellationToken.None));
        }

        public TestRun Run { get; }

        public World World => Run.Get<World>();

        public AssetHandle<Script> Script { get; }

        public ScriptValues CreateValues(string json)
        {
            using JsonDocument document = JsonDocument.Parse(json);

            return World.ScriptValueSets.AddFromFile([
                .. document
                    .RootElement.EnumerateObject()
                    .Select(static member => KeyValuePair.Create(member.Name, member.Value.Clone())),
            ]);
        }

        // Makes an entity with the script, whose copy starts in a later frame.
        public Entity Place() => Place(Script);

        public Entity Place(AssetHandle<Script> script, ScriptValues values = default)
        {
            ScriptContainer scripts = default;
            scripts.Add(script, values);

            return World.Entities.Create([scripts]);
        }

        // Makes an entity with the script, and runs the two frames that find the asset loaded and start the copy.
        public Entity Attach(ScriptValues values = default)
        {
            Entity entity = Place(Script, values);
            RunFrames(2);

            return entity;
        }

        public void SetValues(Entity entity, string json)
        {
            ScriptContainer scripts = default;
            scripts.Add(Script, CreateValues(json));
            World.Entities.Set(entity, scripts);
        }

        public bool HasScript(Entity entity) => World.Entities.Get<ScriptContainer>(entity).Has(Script);

        public void ChangeScript() => Run.WriteAsset<Script>("Counter.script", Script.Id, "changed");

        // Puts the entity as far from a camera as a behavior is that runs one time in intervalFrames frames.
        public void PlaceFarFromTheCamera(Entity entity, int intervalFrames)
        {
            PacingSettings pacing = Run.Get<PacingSettings>();
            pacing.FullRateMetres = 1;
            pacing.MaxIntervalFrames = intervalFrames;
            World.Entities.Create([new Transform(), new Camera()]);
            World.Entities.Set(entity, new Transform { Position = new Vector3(intervalFrames, 0, 0) });
        }

        public void RunFrames(int count, double deltaSec = 0)
        {
            for (int i = 0; i < count; i++)
            {
                Frame frame = Run.CreateNextFrame(deltaSec);
                Run.Update(frame);
                Run.LateUpdate(frame);
            }
        }

        protected override void OnDispose() => GC.KeepAlive(_loaded.Value);
    }

    // A script asset that makes the copies of the test.
    private sealed class ScriptOfCopies(Queue<Func<IScript>> creates) : Script
    {
        public override Result<IScript> Create() =>
            creates.TryDequeue(out Func<IScript>? create)
                ? Result.Success(create())
                : Result.Failure("the test gives no more copies.");
    }

    private sealed class Sweeper : ISystem
    {
        public int Runs { get; private set; }

        public bool Throws { get; init; }

        public void Run(in Frame frame, World world)
        {
            Runs++;
            if (Throws)
                throw new FormatException("The system cannot run.");
        }
    }

    // A behavior that counts its calls, with one value that a file can set, which cannot be negative.
    private sealed class Counter : IBehavior
    {
        public int Step
        {
            get;
            set => field = value >= 0 ? value : throw new FormatException("The step is negative.");
        }

        [JsonIgnore]
        public Action<World>? OnStart { get; init; }

        [JsonIgnore]
        public Action? OnStop { get; init; }

        [JsonIgnore]
        public bool ThrowsInUpdate { get; init; }

        [JsonIgnore]
        public Entity Owner { get; private set; }

        [JsonIgnore]
        public int StepAtStart { get; private set; }

        [JsonIgnore]
        public int Starts { get; private set; }

        [JsonIgnore]
        public int Updates { get; private set; }

        [JsonIgnore]
        public int FixedUpdates { get; private set; }

        [JsonIgnore]
        public int LateUpdates { get; private set; }

        [JsonIgnore]
        public int Stops { get; private set; }

        [JsonIgnore]
        public double LastUpdateDeltaSec { get; private set; }

        public void Start(Entity owner, World world)
        {
            Starts++;
            Owner = owner;
            StepAtStart = Step;
            OnStart?.Invoke(world);
        }

        public void Stop()
        {
            Stops++;
            OnStop?.Invoke();
        }

        public void Update(in Frame frame, Entity owner, World world)
        {
            Updates++;
            LastUpdateDeltaSec = frame.AppDeltaSec;
            if (ThrowsInUpdate)
                throw new FormatException("The script cannot update.");
        }

        public void FixedUpdate(in Frame frame, Entity owner, World world) => FixedUpdates++;

        public void LateUpdate(in Frame frame, Entity owner, World world) => LateUpdates++;
    }

    // A script with a value of more than one part, and one with a fraction.
    private sealed class Walker : IScript
    {
        public Vector3 Offset { get; set; }

        public float Angle { get; set; }

        [JsonIgnore]
        public int Starts { get; private set; }

        public void Start(Entity owner, World world) => Starts++;
    }

    [JsonSerializable(typeof(Counter))]
    [JsonSerializable(typeof(Walker))]
    private sealed partial class StreamerTestsJson : JsonSerializerContext;
}
