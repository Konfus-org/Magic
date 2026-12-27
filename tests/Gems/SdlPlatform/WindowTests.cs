using System.Text;
using Magic.Media;
using Magic.Testing;
using Magic.Threading;
using Magic.Utils;
using Xunit;
using Log = Magic.Debugging.Log;

namespace Magic.SdlPlatform.Tests;

/// <summary>
/// The pace of the frames, the title and the icon, with no window of SDL. The wait only keeps how long it was asked
/// to wait.
/// </summary>
public sealed class WindowTests
{
    private const ulong CabinId = 1;

    private const ulong RedId = 2;

    private const ulong BlueId = 3;

    [Fact]
    public void AFrameThatEndsEarlyWaitsForTheRestOfItsTime()
    {
        using TestRun run = new();
        List<TimeSpan> waits = [];
        Window window = CreateWindow(run, new WindowHandoff(false), new WindowSettings { MaxFrameRate = 50 }, waits);
        window.Update(TestRun.CreateFrame());
        run.Time.Advance(TimeSpan.FromMilliseconds(5));

        window.Update(TestRun.CreateFrame());

        Assert.Equal([TimeSpan.FromMilliseconds(15)], waits);
    }

    [Fact]
    public void AFrameThatEndsLateDoesNotWait()
    {
        using TestRun run = new();
        List<TimeSpan> waits = [];
        Window window = CreateWindow(run, new WindowHandoff(false), new WindowSettings { MaxFrameRate = 50 }, waits);
        window.Update(TestRun.CreateFrame());
        run.Time.Advance(TimeSpan.FromMilliseconds(30));

        window.Update(TestRun.CreateFrame());

        Assert.Empty(waits);
    }

    [Fact]
    public void AFrameAfterALateOneWaitsForAWholeFrame()
    {
        using TestRun run = new();
        List<TimeSpan> waits = [];
        Window window = CreateWindow(run, new WindowHandoff(false), new WindowSettings { MaxFrameRate = 50 }, waits);
        window.Update(TestRun.CreateFrame());
        run.Time.Advance(TimeSpan.FromMilliseconds(30));
        window.Update(TestRun.CreateFrame());

        window.Update(TestRun.CreateFrame());

        Assert.Equal([TimeSpan.FromMilliseconds(20)], waits);
    }

    [Fact]
    public void AWindowWithoutTheFocusHasACapOfItsOwn()
    {
        using TestRun run = new();
        List<TimeSpan> waits = [];
        WindowSettings settings = new() { MaxFrameRate = 50, UnfocusedMaxFrameRate = 10 };
        Window window = CreateWindow(run, new WindowHandoff(true) { IsFocused = false }, settings, waits);
        window.Update(TestRun.CreateFrame());

        window.Update(TestRun.CreateFrame());

        Assert.Equal([TimeSpan.FromMilliseconds(100)], waits);
    }

    [Fact]
    public void ACapOfZeroHoldsNoFrameBack()
    {
        using TestRun run = new();
        List<TimeSpan> waits = [];
        WindowSettings settings = new() { MaxFrameRate = 50 };
        Window window = CreateWindow(run, new WindowHandoff(false), settings, waits);
        window.Update(TestRun.CreateFrame());
        settings.MaxFrameRate = 0;

        window.Update(TestRun.CreateFrame());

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

    [Fact]
    public void TheImageOfANewIconGoesToThePlatformThread()
    {
        using TestRun run = CreateRunOfIcons();
        WindowHandoff handoff = new(true);
        Window window = CreateWindow(run, handoff, new WindowSettings(), []);

        window.Icon = new AssetHandle<Icon>(CabinId);
        run.UpdateUntil(() => handoff.IconToShow is not null);

        Assert.Equal("red!", GetPixels(handoff.IconToShow));
    }

    [Fact]
    public void AnIconWhoseImageChangedGoesToThePlatformThreadAgain()
    {
        using TestRun run = CreateRunOfIcons();
        WindowHandoff handoff = new(true);
        Window window = ShowCabin(run, handoff);

        run.WriteAsset<Texture>("Red.texel", RedId, "pink");
        window.Update(run.CreateNextFrame());
        run.UpdateUntil(() => handoff.IconToShow is not null);

        Assert.Equal("pink", GetPixels(handoff.IconToShow));
    }

    [Fact]
    public void AnIconWhoseFileChangedShowsItsNewImage()
    {
        using TestRun run = CreateRunOfIcons();
        WindowHandoff handoff = new(true);
        Window window = ShowCabin(run, handoff);

        run.WriteAsset<Icon>("Cabin.icon", CabinId, GetIconText(BlueId));
        window.Update(run.CreateNextFrame());
        run.UpdateUntil(() => handoff.IconToShow is not null);

        Assert.Equal("blue", GetPixels(handoff.IconToShow));
    }

    [Fact]
    public void AnIconWhoseImageComesAfterItFailedIsShown()
    {
        using TestRun run = CreateRunOfIcons();
        WindowHandoff handoff = new(true);
        Window window = CreateWindow(run, handoff, new WindowSettings(), []);
        run.WriteAsset<Icon>("Late.icon", 4, GetIconText(5));
        window.Icon = new AssetHandle<Icon>(4);
        run.UpdateUntil(() => run.Logged.Warnings.Count > 0);

        run.WriteAsset<Texture>("Late.texel", 5, "late");
        window.Update(run.CreateNextFrame());
        run.UpdateUntil(() => handoff.IconToShow is not null);

        Assert.Equal("late", GetPixels(handoff.IconToShow));
    }

    // A window that shows the icon of the cabin, which the platform thread has taken.
    private static Window ShowCabin(TestRun run, WindowHandoff handoff)
    {
        Window window = CreateWindow(run, handoff, new WindowSettings(), []);
        window.Icon = new AssetHandle<Icon>(CabinId);
        run.UpdateUntil(() => handoff.IconToShow is not null);
        handoff.IconToShow = null;

        return window;
    }

    // A run whose project holds an icon and its image of one texel, whose bytes are the text of its file.
    private static TestRun CreateRunOfIcons() =>
        new(
            [
                new TestAsset("Cabin.icon", CabinId, nameof(Icon), GetIconText(RedId)),
                new TestAsset("Red.texel", RedId, nameof(Texture), "red!"),
                new TestAsset("Blue.texel", BlueId, nameof(Texture), "blue"),
            ],
            static gem =>
                gem.Provides(static _ => new TextImporter<Texture>(
                    ".texel",
                    static text =>
                        Result.Success(
                            new Texture
                            {
                                Width = 1,
                                Height = 1,
                                Format = TextureFormat.Rgba8Srgb,
                                Pixels = Encoding.UTF8.GetBytes(text),
                                Levels = [new TextureLevel(1, 1, 0, 4)],
                            }
                        )
                ))
        );

    private static string GetIconText(ulong image) => $$"""{ "image": { "id": {{image}} } }""";

    private static string GetPixels(Texture? image) =>
        image is null ? string.Empty : Encoding.UTF8.GetString(image.Pixels.Span);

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
