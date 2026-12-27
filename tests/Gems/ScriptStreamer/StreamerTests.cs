using System.Collections.Immutable;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Gem;
using Magic.Media;
using Magic.Media.Pipeline;
using Magic.Scripting;
using Magic.Testing;
using Magic.Utils;
using Magic.Worlds;
using Xunit;

namespace Magic.ScriptStreamer.Tests;

/// <summary>
/// The scripts of the entities of a world: when a copy starts, runs, takes new values and stops.
/// </summary>
/// <remarks>
/// Each test has a run with the ECS gem, this gem and a test gem that reads a script asset as the script that the
/// test gives.
/// </remarks>
[Collection<ArchWorlds>]
public sealed partial class StreamerTests
{
    [Fact]
    public void AScriptOfAnEntityStartsOnceItsAssetLoaded()
    {
        Counter counter = new();
        using TestRun run = CreateRun(() => counter);
        AssetHandle<Script> script = LoadScript(run, out Result<Script> held);

        Entity entity = Attach(run, script);

        Assert.Equal(entity, counter.Owner);
        GC.KeepAlive(held);
    }

    [Fact]
    public void AScriptStartsWithTheValuesOfItsSlot()
    {
        Counter counter = new();
        using TestRun run = CreateRun(() => counter);
        AssetHandle<Script> script = LoadScript(run, out Result<Script> held);

        Attach(
            run,
            script,
            run.Get<World>().ScriptValueSets.AddFromFile([KeyValuePair.Create("step", JsonElement.Parse("3"))])
        );

        Assert.Equal(3, counter.Step);
        GC.KeepAlive(held);
    }

    [Fact]
    public void ABehaviorRunsInTheUpdate()
    {
        Counter counter = new();
        using TestRun run = CreateRun(() => counter);
        AssetHandle<Script> script = LoadScript(run, out Result<Script> held);
        Attach(run, script);
        int before = counter.Updates;

        run.Update(run.CreateNextFrame());

        Assert.Equal(before + 1, counter.Updates);
        GC.KeepAlive(held);
    }

    [Fact]
    public void ABehaviorRunsInTheFixedStep()
    {
        Counter counter = new();
        using TestRun run = CreateRun(() => counter);
        AssetHandle<Script> script = LoadScript(run, out Result<Script> held);
        Attach(run, script);

        run.FixedUpdate(run.CreateNextFrame());

        Assert.Equal(1, counter.FixedUpdates);
        GC.KeepAlive(held);
    }

    [Fact]
    public void ABehaviorRunsInTheLateUpdate()
    {
        Counter counter = new();
        using TestRun run = CreateRun(() => counter);
        AssetHandle<Script> script = LoadScript(run, out Result<Script> held);
        Attach(run, script);

        run.LateUpdate(run.CreateNextFrame());

        Assert.Equal(1, counter.LateUpdates);
        GC.KeepAlive(held);
    }

    [Fact]
    public void ASystemRunsInTheUpdate()
    {
        Sweeper sweeper = new();
        using TestRun run = CreateRun(() => sweeper);
        AssetHandle<Script> script = LoadScript(run, out Result<Script> held);
        Attach(run, script);
        int before = sweeper.Runs;

        run.Update(run.CreateNextFrame());

        Assert.Equal(before + 1, sweeper.Runs);
        GC.KeepAlive(held);
    }

    [Fact]
    public void AScriptStopsWhenItsEntityIsDestroyed()
    {
        Counter counter = new();
        using TestRun run = CreateRun(() => counter);
        AssetHandle<Script> script = LoadScript(run, out Result<Script> held);
        Entity entity = Attach(run, script);
        run.Get<World>().Destroy(entity);

        run.Update(run.CreateNextFrame());

        Assert.Equal(1, counter.Stops);
        GC.KeepAlive(held);
    }

    [Fact]
    public void AScriptStopsWhenItsHandleIsTakenOffTheEntity()
    {
        Counter counter = new();
        using TestRun run = CreateRun(() => counter);
        AssetHandle<Script> script = LoadScript(run, out Result<Script> held);
        Entity entity = Attach(run, script);
        run.Get<World>().Mutate<ScriptContainer>(entity).Remove(script);

        run.Update(run.CreateNextFrame());

        Assert.Equal(1, counter.Stops);
        GC.KeepAlive(held);
    }

    [Fact]
    public void EachScriptStopsWhenTheRunEnds()
    {
        Counter counter = new();
        TestRun run = CreateRun(() => counter);
        AssetHandle<Script> script = LoadScript(run, out Result<Script> held);
        Attach(run, script);

        run.Dispose();

        Assert.Equal(1, counter.Stops);
        GC.KeepAlive(held);
    }

    [Fact]
    public void AChangedScriptAssetStopsItsCopies()
    {
        Counter counter = new();
        using TestRun run = CreateRun(() => counter);
        AssetHandle<Script> script = LoadScript(run, out Result<Script> held);
        Attach(run, script);
        run.WriteAsset<Script>("Counter.script", script.Id, "changed");

        run.Update(run.CreateNextFrame());

        Assert.Equal(1, counter.Stops);
        GC.KeepAlive(held);
    }

    [Fact]
    public void AChangedScriptAssetStartsANewCopyOnItsEntities()
    {
        List<Counter> made = [];
        using TestRun run = CreateRun(() =>
        {
            made.Add(new Counter());

            return made[^1];
        });
        AssetHandle<Script> script = LoadScript(run, out Result<Script> held);
        Entity entity = Attach(run, script);
        run.WriteAsset<Script>("Counter.script", script.Id, "changed");

        run.UpdateUntil(() => made.Count == 2);

        Assert.Equal(entity, made[1].Owner);
        GC.KeepAlive(held);
    }

    [Fact]
    public void NewValuesInTheSlotReachTheCopyThatRuns()
    {
        List<Counter> made = [];
        using TestRun run = CreateRun(() =>
        {
            made.Add(new Counter());

            return made[^1];
        });
        AssetHandle<Script> script = LoadScript(run, out Result<Script> held);
        Entity entity = Attach(run, script);
        ref ScriptContainer scripts = ref run.Get<World>().Mutate<ScriptContainer>(entity);
        scripts.Remove(script);
        scripts.Add(
            script,
            run.Get<World>().ScriptValueSets.AddFromFile([KeyValuePair.Create("step", JsonElement.Parse("7"))])
        );

        run.Update(run.CreateNextFrame());

        Assert.Equal(7, Assert.Single(made).Step);
        GC.KeepAlive(held);
    }

    [Fact]
    public void AScriptThatThrowsInTheUpdateStops()
    {
        Counter counter = new() { ThrowsInUpdate = true };
        using TestRun run = CreateRun(() => counter);
        AssetHandle<Script> script = LoadScript(run, out Result<Script> held);

        Attach(run, script);

        Assert.Equal(1, counter.Stops);
        GC.KeepAlive(held);
    }

    [Fact]
    public void AScriptThatThrowsInTheUpdateIsTakenOffItsEntity()
    {
        Counter counter = new() { ThrowsInUpdate = true };
        using TestRun run = CreateRun(() => counter);
        AssetHandle<Script> script = LoadScript(run, out Result<Script> held);

        Entity entity = Attach(run, script);

        Assert.False(run.Get<World>().Get<ScriptContainer>(entity).Has(script));
        GC.KeepAlive(held);
    }

    [Fact]
    public void AScriptThatThrowsAsItStartsIsTakenOffItsEntity()
    {
        Counter counter = new() { ThrowsInStart = true };
        using TestRun run = CreateRun(() => counter);
        AssetHandle<Script> script = LoadScript(run, out Result<Script> held);

        Entity entity = Attach(run, script);

        Assert.False(run.Get<World>().Get<ScriptContainer>(entity).Has(script));
        GC.KeepAlive(held);
    }

    [Fact]
    public void ASaveKeepsTheStateOfACopyInItsSlot()
    {
        Counter counter = new();
        using TestRun run = CreateRun(() => counter);
        AssetHandle<Script> script = LoadScript(run, out Result<Script> held);
        Entity entity = Attach(run, script);
        counter.Step = 9;

        run.Get<Streamer>().OnWorldSaving();

        ScriptSlot slot = run.Get<World>().Get<ScriptContainer>(entity)[0];
        Assert.Equal(
            9,
            run.Get<World>().ScriptValueSets.Get(slot.Values).Single(value => value.Key == "step").Value.GetInt32()
        );
        GC.KeepAlive(held);
    }

    [Fact]
    public void ABehaviorFarFromTheCameraRunsLessOften()
    {
        Counter counter = new();
        using TestRun run = CreateRun(() => counter);
        AssetHandle<Script> script = LoadScript(run, out Result<Script> held);
        World world = run.Get<World>();
        world.Create([new Transform(), new Camera()]);
        Entity entity = Attach(run, script);
        world.Set(entity, new Transform { Position = new Vector3(640, 0, 0) });
        run.Update(run.CreateNextFrame());
        int before = counter.Updates;

        for (int frame = 0; frame < 10; frame++)
        {
            run.Update(run.CreateNextFrame());
        }

        Assert.Equal(before + 1, counter.Updates);
        GC.KeepAlive(held);
    }

    [Fact]
    public void ABehaviorThatRunsLessOftenGetsTheTimeSinceItsLastCall()
    {
        Counter counter = new();
        using TestRun run = CreateRun(() => counter);
        AssetHandle<Script> script = LoadScript(run, out Result<Script> held);
        World world = run.Get<World>();
        world.Create([new Transform(), new Camera()]);
        Entity entity = Attach(run, script);
        world.Set(entity, new Transform { Position = new Vector3(640, 0, 0) });

        for (int frame = 0; frame < 30; frame++)
        {
            Frame next = run.CreateNextFrame(deltaSec: 0.5);
            run.Update(next);
            run.LateUpdate(next);
        }

        Assert.Equal(5, counter.LastUpdateDeltaSec, 6);
        GC.KeepAlive(held);
    }

    // A run with the ECS, the streamer, and a gem that reads a .script file as the script that
    // make gives.
    private static TestRun CreateRun(Func<IScript> make) =>
        new(
            ArchEcs.Registration.Register,
            Registration.Register,
            gem => gem.Json(StreamerTestsJson.Default).Provides(_ => new ScriptFile(make))
        );

    // Writes the script asset and loads it. The caller holds what loaded, so the streamer finds it loaded.
    private static AssetHandle<Script> LoadScript(TestRun run, out Result<Script> held)
    {
        AssetHandle<Script> script = run.WriteAsset<Script>("Counter.script", 1, string.Empty);
        held = run.Wait(run.Get<Assets>().LoadAsync(script, null, CancellationToken.None));

        return script;
    }

    // Makes an entity with the script, and runs the two updates that find the asset loaded and start the copy.
    private static Entity Attach(TestRun run, AssetHandle<Script> script, ScriptValues values = default)
    {
        ScriptContainer scripts = default;
        scripts.Add(script, values);
        Entity entity = run.Get<World>().Create([scripts]);
        run.Update(run.CreateNextFrame());
        run.Update(run.CreateNextFrame());

        return entity;
    }

    // Reads a script asset as the script that the test gives.
    private sealed class ScriptFile(Func<IScript> make) : IAssetImporter<Script>
    {
        public int Version => 1;

        public ImmutableArray<string> Extensions => [".script"];

        public Task<Result<Script>> ImportAsync(
            AssetFile file,
            IProgress<LoadProgress>? progress,
            CancellationToken cancel
        ) => Task.FromResult(Result.Success<Script>(new Made(make)));

        private sealed class Made(Func<IScript> make) : Script
        {
            public override Result<IScript> Create() => Result.Success(make());
        }
    }

    private sealed class Sweeper : ISystem
    {
        public int Runs { get; private set; }

        public void Run(in Frame frame, World world) => Runs++;
    }

    // A behaviour that counts its calls, with one value that a file can set.
    private sealed class Counter : IBehavior
    {
        public int Step { get; set; }

        [JsonIgnore]
        public bool ThrowsInStart { get; set; }

        [JsonIgnore]
        public bool ThrowsInUpdate { get; set; }

        [JsonIgnore]
        public Entity Owner { get; private set; }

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

        public void Start(Entity owner, World world, Services services)
        {
            if (ThrowsInStart)
                throw new FormatException("The script cannot start.");

            Owner = owner;
        }

        public void Stop() => Stops++;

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

    [JsonSerializable(typeof(Counter))]
    private sealed partial class StreamerTestsJson : JsonSerializerContext;
}
