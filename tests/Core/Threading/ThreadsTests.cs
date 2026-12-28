using Magic.Testing;
using Magic.Threading;
using Magic.Utils;
using Xunit;
using Log = Magic.Debugging.Log;

namespace Magic.Tests.Threading;

/// <summary>
/// The engine's threads as places to step onto.
/// </summary>
/// <remarks>
/// What is posted to a thread runs when it pumps. A thread that was started is no longer the thread that made it.
/// </remarks>
public sealed class ThreadsTests
{
    [Fact]
    public void ThrowIfNotOnThrowsOnAnotherThread()
    {
        using TestRun run = new();
        Threads threads = run.Get<Threads>();

        Exception? thrown = run.Wait(Task.Run(() => Record.Exception(() => threads.ThrowIfNotOn(EngineThread.Render))));

        Assert.Contains(nameof(EngineThread.Render), thrown?.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void EnterFromAnotherThreadGoesOnOnTheEngineThread()
    {
        using TestRun run = new();
        Threads threads = run.Get<Threads>();

        bool isOnThread = run.Wait(
            Task.Run(async () =>
            {
                await threads.Enter(EngineThread.Game);

                return threads.IsCurrent(EngineThread.Game);
            })
        );

        Assert.True(isOnThread);
    }

    [Fact]
    public void EnterOfTheCurrentThreadDoesNotWait()
    {
        Threads threads = new(new Log(new FakeTime()));

        ThreadEntry entry = threads.Enter(EngineThread.Game);

        Assert.True(entry.IsCompleted);
    }

    [Fact]
    public void EnterNextWaitsAlsoOnTheCurrentThread()
    {
        Threads threads = new(new Log(new FakeTime()));

        ThreadEntry entry = threads.EnterNext(EngineThread.Game);

        Assert.False(entry.IsCompleted);
    }

    [Fact]
    public void WhatIsPostedRunsWhenTheThreadPumps()
    {
        Threads threads = new(new Log(new FakeTime()));
        int ran = 0;
        threads.Post(EngineThread.Game, () => ran++);

        threads.Pump(EngineThread.Game);

        Assert.Equal(1, ran);
    }

    [Fact]
    public void WhatIsPostedToAThreadDoesNotRunInThePumpOfAnother()
    {
        Threads threads = new(new Log(new FakeTime()));
        int ran = 0;
        threads.Post(EngineThread.Render, () => ran++);

        threads.Pump(EngineThread.Game);

        Assert.Equal(0, ran);
    }

    [Fact]
    public void WorkThatThrowsDoesNotStopTheWorkAfterIt()
    {
        Threads threads = new(new Log(new FakeTime()));
        int ran = 0;
        threads.Post(EngineThread.Game, () => throw new InvalidOperationException("The work fails."));
        threads.Post(EngineThread.Game, () => ran++);

        threads.Pump(EngineThread.Game);

        Assert.Equal(1, ran);
    }

    [Fact]
    public void WhatAPumpPostsForTheNextPumpDoesNotRunInThatPump()
    {
        Threads threads = new(new Log(new FakeTime()));
        int ran = 0;
        threads.PostNext(EngineThread.Game, () => threads.PostNext(EngineThread.Game, () => ran++));

        threads.Pump(EngineThread.Game);

        Assert.Equal(0, ran);
    }

    [Fact]
    public void AStartedThreadIsNotTheThreadThatStartedIt()
    {
        Threads threads = new(new Log(new FakeTime()));

        using Subscription started = threads.Start(
            EngineThread.Game,
            () =>
            {
                while (threads.IsRunning(EngineThread.Game))
                {
                    Thread.Yield();
                }
            }
        );

        Assert.False(threads.IsCurrent(EngineThread.Game));
    }

    [Fact]
    public void TheThreadThatEndsAStartedThreadTakesItsPlace()
    {
        Threads threads = new(new Log(new FakeTime()));
        Subscription started = threads.Start(
            EngineThread.Game,
            () =>
            {
                while (threads.IsRunning(EngineThread.Game))
                {
                    Thread.Yield();
                }
            }
        );

        started.Dispose();

        Assert.True(threads.IsCurrent(EngineThread.Game));
    }
}
