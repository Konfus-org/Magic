using Magic.Media;
using Magic.Testing;
using Magic.Threading;
using Xunit;
using Log = Magic.Debugging.Log;

namespace Magic.SdlPlatform.Tests;

/// <summary>
/// The pace of the frames and the title, with no window of SDL. The wait only keeps how long it was asked to wait.
/// </summary>
public sealed class WindowTests
{
    [Fact]
    public void AFrameThatEndsEarlyWaitsForTheRestOfItsTime()
    {
        using TestRun run = new();
        List<TimeSpan> waits = [];
        Window window = CreateWindow(run, new WindowHandoff(false), new WindowSettings { MaxFrameRate = 50 }, waits);
        window.Update();
        run.Time.Advance(TimeSpan.FromMilliseconds(5));

        window.Update();

        Assert.Equal([TimeSpan.FromMilliseconds(15)], waits);
    }

    [Fact]
    public void AFrameThatEndsLateDoesNotWait()
    {
        using TestRun run = new();
        List<TimeSpan> waits = [];
        Window window = CreateWindow(run, new WindowHandoff(false), new WindowSettings { MaxFrameRate = 50 }, waits);
        window.Update();
        run.Time.Advance(TimeSpan.FromMilliseconds(30));

        window.Update();

        Assert.Empty(waits);
    }

    [Fact]
    public void AFrameAfterALateOneWaitsForAWholeFrame()
    {
        using TestRun run = new();
        List<TimeSpan> waits = [];
        Window window = CreateWindow(run, new WindowHandoff(false), new WindowSettings { MaxFrameRate = 50 }, waits);
        window.Update();
        run.Time.Advance(TimeSpan.FromMilliseconds(30));
        window.Update();

        window.Update();

        Assert.Equal([TimeSpan.FromMilliseconds(20)], waits);
    }

    [Fact]
    public void AWindowWithoutTheFocusHasACapOfItsOwn()
    {
        using TestRun run = new();
        List<TimeSpan> waits = [];
        WindowSettings settings = new() { MaxFrameRate = 50, UnfocusedMaxFrameRate = 10 };
        Window window = CreateWindow(run, new WindowHandoff(true) { IsFocused = false }, settings, waits);
        window.Update();

        window.Update();

        Assert.Equal([TimeSpan.FromMilliseconds(100)], waits);
    }

    [Fact]
    public void ACapOfZeroHoldsNoFrameBack()
    {
        using TestRun run = new();
        List<TimeSpan> waits = [];
        WindowSettings settings = new() { MaxFrameRate = 50 };
        Window window = CreateWindow(run, new WindowHandoff(false), settings, waits);
        window.Update();
        settings.MaxFrameRate = 0;

        window.Update();

        Assert.Empty(waits);
    }

    [Fact]
    public void ANewTitleGoesToThePlatformThread()
    {
        using TestRun run = new();
        WindowHandoff handoff = new(true);
        Window window = CreateWindow(run, handoff, new WindowSettings(), []);

        window.Title = "Cabin";

        Assert.Equal("Cabin", handoff.TitleToShow);
    }

    [Fact]
    public void ANewTitleIsTheTitleOfTheWindow()
    {
        using TestRun run = new();
        Window window = CreateWindow(run, new WindowHandoff(true), new WindowSettings(), []);

        window.Title = "Cabin";

        Assert.Equal("Cabin", window.Title);
    }

    [Fact]
    public void ATitleFromAnotherThreadThrows()
    {
        using TestRun run = new();
        Window window = CreateWindow(run, new WindowHandoff(true), new WindowSettings(), []);

        Exception? thrown = run.Wait(
            Task.Run(() => Record.Exception(() => window.Title = "Cabin"), CancellationToken.None)
        );

        Assert.IsType<InvalidOperationException>(thrown);
    }

    [Fact]
    public void TheWindowHasTheSizeAndTheScaleThatThePlatformThreadRead()
    {
        using TestRun run = new();
        WindowHandoff handoff = new(true)
        {
            Width = 1920,
            Height = 1080,
            DisplayScale = 1.5f,
        };

        Window window = CreateWindow(run, handoff, new WindowSettings(), []);

        Assert.Equal((1920, 1080, 1.5f), (window.Width, window.Height, window.DisplayScale));
    }

    private static Window CreateWindow(
        TestRun run,
        WindowHandoff handoff,
        WindowSettings settings,
        List<TimeSpan> waits
    ) =>
        new(
            null,
            handoff,
            settings,
            run.Get<App>(),
            run.Get<Threads>(),
            run.Get<Assets>(),
            run.Time,
            waits.Add,
            run.Get<Log>()
        );
}
