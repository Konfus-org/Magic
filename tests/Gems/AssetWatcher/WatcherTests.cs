using System.Diagnostics.Metrics;
using Magic.Events;
using Magic.Files;
using Magic.Gem;
using Magic.Media;
using Magic.Testing;
using Magic.Utils;
using Magic.Worlds;
using Xunit;
using Log = Magic.Debugging.Log;
using Metrics = Magic.Debugging.Metrics;

namespace Magic.AssetWatcher.Tests;

/// <summary>
/// What the watcher gives to the assets, and when. The files and the clock are in memory.
/// </summary>
/// <remarks>
/// The watcher waits on another thread. So each test waits until its timer is there, and then moves the clock on.
/// </remarks>
public sealed class WatcherTests
{
    // The time that the files must stay unchanged.
    private static readonly TimeSpan _settleTime = TimeSpan.FromMilliseconds(300);

    [Fact]
    public void AFileThatChangesIsReadAgainOnceItSettles()
    {
        List<ulong> changed = [];
        using TestRun run = CreateRun(changed);
        using Watcher watcher = CreateWatcher(run);
        Write(run, "Tree.prefab");
        run.UpdateUntil(() => run.Time.HasTimer);

        run.Time.Advance(_settleTime);

        run.UpdateUntil(() => changed.Count > 0);
        Assert.Equal([Scene.TreeId], changed);
    }

    [Fact]
    public void AFileThatChangesIsNotReadAgainBeforeItSettles()
    {
        using TestRun run = CreateRun([]);
        using Watcher watcher = CreateWatcher(run);
        Write(run, "Tree.prefab");
        run.UpdateUntil(() => run.Time.HasTimer);

        run.Time.Advance(_settleTime - TimeSpan.FromMilliseconds(1));

        Assert.True(run.Time.HasTimer);
    }

    [Fact]
    public void AChangeWhileTheFilesSettleStartsTheWaitAgain()
    {
        List<ulong> changed = [];
        using TestRun run = CreateRun(changed);
        using Watcher watcher = CreateWatcher(run);
        Write(run, "Tree.prefab");
        run.UpdateUntil(() => run.Time.HasTimer);
        run.Time.Advance(TimeSpan.FromMilliseconds(200));
        Write(run, "Tree.prefab");

        run.Time.Advance(TimeSpan.FromMilliseconds(100));

        // With no new wait, no timer comes again. One more frame takes what a reload before it told.
        run.UpdateUntil(() => run.Time.HasTimer);
        run.Update(run.CreateNextFrame());
        Assert.Empty(changed);
    }

    [Fact]
    public void TheFilesThatChangeTogetherAreReadAgainInOneReload()
    {
        List<ulong> changed = [];
        using TestRun run = CreateRun(changed);
        using Watcher watcher = CreateWatcher(run);
        int reloadCount = 0;
        using MeterListener listener = new();
        listener.InstrumentPublished = (instrument, listening) =>
        {
            if (run.Get<Metrics>().Has(instrument) && instrument.Name == "magic.core.assets.index.duration")
                listening.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<double>((_, _, _, _) => Interlocked.Increment(ref reloadCount));
        listener.Start();
        Write(run, "Tree.prefab");
        Write(run, "Yard.domain");
        run.UpdateUntil(() => run.Time.HasTimer);

        run.Time.Advance(_settleTime);

        run.UpdateUntil(() => changed.Contains(Scene.TreeId) && changed.Contains(Scene.YardId));
        Assert.Equal(1, Volatile.Read(ref reloadCount));
    }

    [Fact]
    public void AFileThatChangesAfterAReloadIsReadAgainToo()
    {
        List<ulong> changed = [];
        using TestRun run = CreateRun(changed);
        using Watcher watcher = CreateWatcher(run);
        Write(run, "Tree.prefab");
        run.UpdateUntil(() => run.Time.HasTimer);
        run.Time.Advance(_settleTime);
        run.UpdateUntil(() => changed.Count > 0);
        Write(run, "Yard.domain");
        run.UpdateUntil(() => run.Time.HasTimer);

        run.Time.Advance(_settleTime);

        run.UpdateUntil(() => changed.Count > 1);
        Assert.Equal([Scene.TreeId, Scene.YardId], changed);
    }

    [Fact]
    public void AFileThatChangesGivesItsNewValueOnceItSettles()
    {
        List<ulong> changed = [];
        using TestRun run = CreateRun(changed, new TestAsset("Paint.slang", 50, nameof(Shader), "before"));
        AssetHandle<Shader> paint = new(50);
        Result<Shader> held = run.Wait(run.Get<Assets>().LoadAsync(paint, null, CancellationToken.None));
        using Watcher watcher = CreateWatcher(run);
        Write(run, "Paint.slang");
        run.UpdateUntil(() => run.Time.HasTimer);
        run.Time.Advance(_settleTime);
        run.UpdateUntil(() => changed.Count > 0);

        Result<Shader> loaded = run.Wait(run.Get<Assets>().LoadAsync(paint, null, CancellationToken.None));

        Assert.Equal("changed", loaded.Value?.Text);
        GC.KeepAlive(held);
    }

    [Fact]
    public void AFolderThatCannotBeWatchedWarnsWithItsName()
    {
        using TestRun run = CreateRun([]);
        run.Files.Delete(run.Folders.Resources, recursive: true);

        using Watcher watcher = CreateWatcher(run);

        Assert.Contains(
            run.Folders.Resources,
            Assert.Single(run.Logged.Messages, static line => line.Contains("not watched", StringComparison.Ordinal)),
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void AFolderThatCannotBeWatchedLeavesTheOthersWatched()
    {
        List<ulong> changed = [];
        using TestRun run = CreateRun(changed);
        run.Files.Delete(run.Folders.Resources, recursive: true);
        using Watcher watcher = CreateWatcher(run);
        Write(run, "Tree.prefab");
        run.UpdateUntil(() => run.Time.HasTimer);

        run.Time.Advance(_settleTime);

        run.UpdateUntil(() => changed.Count > 0);
        Assert.Equal([Scene.TreeId], changed);
    }

    [Fact]
    public void TheEndOfTheWatcherEndsTheWaitForTheFilesToSettle()
    {
        using TestRun run = CreateRun([]);
        using Watcher watcher = CreateWatcher(run);
        Write(run, "Tree.prefab");
        run.UpdateUntil(() => run.Time.HasTimer);

        watcher.Dispose();

        // The timer goes on the thread that waits for it, so the test waits for that. A wait that never ends fails here.
        run.UpdateUntil(() => !run.Time.HasTimer);
    }

    private static Watcher CreateWatcher(TestRun run) => new(run.Get<Assets>(), run.Files, run.Time, run.Get<Log>());

    // A run whose project holds the tree, the yard and more, and that adds the id of each asset that is read again to
    // changed.
    private static TestRun CreateRun(List<ulong> changed, params ReadOnlySpan<TestAsset> more)
    {
        return new TestRun([.. Scene.Assets, .. more], Register);

        void Register(GemRegistration gem) => gem.Update(_ => Collect);

        void Collect(in Frame frame)
        {
            foreach (AssetChanged change in frame.Events.Get<AssetChanged>())
            {
                changed.Add(change.Id);
            }
        }
    }

    private static void Write(TestRun run, string name) =>
        run.Files.WriteText(IFileSystem.Combine(TestRun.ProjectFolder, name), "changed");
}
