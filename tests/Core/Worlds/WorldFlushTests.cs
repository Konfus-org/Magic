using System.Text.Json;
using Magic.Ecs.Components;
using Magic.Media;
using Magic.Projects;
using Magic.Testing;
using Magic.Utils;
using Magic.Worlds;
using Xunit;

namespace Magic.Tests.Worlds;

/// <summary>
/// A flush of the world frees the script state that a save kept and that no entity holds. It waits for a load that
/// runs, and it leaves the state that a save still writes.
/// </summary>
public sealed class WorldFlushTests
{
    private const ulong ScriptId = 9;

    [Fact]
    public void AFlushFreesTheStateOfASaveThatNoEntityHolds()
    {
        using TestRun run = CreateRun();
        ScriptValues state = ScriptValues.OfSave([Value("health", "3")]);

        Flush(run);

        Assert.Empty(state.All);
    }

    [Fact]
    public void AFlushKeepsTheStateOfASaveThatAnEntityHolds()
    {
        using TestRun run = CreateRun();
        AssetHandle<Script> script = new(ScriptId);
        ScriptContainer scripts = default;
        scripts.Add(script);
        scripts.Keep(script, [Value("health", "4")]);
        ScriptValues state = scripts[0].Values;
        run.Get<World>().Create([scripts]);

        Flush(run);

        Assert.Single(state.All);
    }

    [Fact]
    public void AFlushThatStartsDuringAnOpenDoesNotEndBeforeTheDomainArrived()
    {
        Arrival arrival = new();
        using TestRun run = CreateRun(gem => gem.Provides(_ => arrival));
        World world = run.Get<World>();
        Task<Result> open = world.OpenAsync(new AssetHandle<Domain>(Scene.YardId), null, CancellationToken.None);

        Task flush = world.FlushAsync(CancellationToken.None);
        arrival.Flush = flush;
        run.UpdateUntil(() => open.IsCompleted && flush.IsCompleted);

        Assert.Equal([false], arrival.WasFlushDone);
    }

    [Fact]
    public void AFlushLeavesTheStateWhileASaveStillWrites()
    {
        SlowSerializer serializer = new();
        using TestRun run = CreateRun(gem => gem.Provides<ISaveSerializer>(_ => serializer));
        World world = run.Get<World>();
        Task<Result> open = world.OpenAsync(new AssetHandle<Domain>(Scene.YardId), null, CancellationToken.None);
        run.UpdateUntil(() => open.IsCompleted);
        Task<Result<byte[]>> saving = world.SaveAsync(CancellationToken.None);
        run.UpdateUntil(() => serializer.IsWriting);
        ScriptValues state = ScriptValues.OfSave([Value("health", "5")]);

        Flush(run);

        // The write ends before the check, so that a check that fails leaves no thread that waits.
        bool isKept = !state.All.IsEmpty;
        serializer.Release();
        run.Wait(saving);
        Assert.True(isKept);
    }

    private static KeyValuePair<string, JsonElement> Value(string name, string json) =>
        KeyValuePair.Create(name, JsonElement.Parse(json));

    // A run with the ECS, whose project holds the files of the scene.
    private static TestRun CreateRun(params ReadOnlySpan<Action<GemDescription>> gems) =>
        new(Scene.Assets, [ArchEcs.Registration.Register, Scene.Register, .. gems]);

    // Runs the frames of the world until a flush ends. A flush that threw fails the test here.
    private static void Flush(TestRun run)
    {
        Task flush = run.Get<World>().FlushAsync(CancellationToken.None);
        run.UpdateUntil(() => flush.IsCompleted);
        Assert.True(flush.IsCompletedSuccessfully);
    }

    // Keeps whether the flush had ended each time that a domain arrived. A domain that arrives before the test gave
    // the flush counts as ended, so that the test fails.
    private sealed class Arrival : IHookIntoDomainLoading
    {
        public Task? Flush { get; set; }

        public List<bool> WasFlushDone { get; } = [];

        public Task OnDomainArrivedAsync(CancellationToken cancel)
        {
            WasFlushDone.Add(Flush is null || Flush.IsCompleted);

            return Task.CompletedTask;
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
