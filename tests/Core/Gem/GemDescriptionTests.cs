using System.Text;
using Magic.Files;
using Magic.Gem;
using Magic.Graphics.Output;
using Magic.Media;
using Magic.Platform;
using Magic.Testing;
using Magic.Utils;
using Magic.Worlds;
using Xunit;

namespace Magic.Tests.Gem;

/// <summary>
/// What a run does with each thing that a gem registers.
/// </summary>
public sealed class GemDescriptionTests
{
    [Fact]
    public void AnUpdateHookGetsTheFrame()
    {
        List<double> steps = [];
        using TestRun run = new(gem => gem.Update(_ => (in Frame frame) => steps.Add(frame.AppDeltaSec)));

        run.Update(run.CreateNextFrame(deltaSec: 0.5));

        Assert.Equal([0.5], steps);
    }

    [Fact]
    public void AHookOfTheFixedStepRunsInTheFixedStep()
    {
        List<double> steps = [];
        using TestRun run = new(gem => gem.FixedUpdate(_ => (in Frame frame) => steps.Add(frame.SimDeltaSec)));

        run.FixedUpdate(run.CreateNextFrame(deltaSec: 0.5));

        Assert.Equal([0.5], steps);
    }

    [Fact]
    public void ALateUpdateHookGetsTheFrame()
    {
        List<double> steps = [];
        using TestRun run = new(gem => gem.LateUpdate(_ => (in Frame frame) => steps.Add(frame.AppDeltaSec)));

        run.LateUpdate(run.CreateNextFrame(deltaSec: 0.5));

        Assert.Equal([0.5], steps);
    }

    [Fact]
    public void ADebugViewOfAGemCanBeShownByItsKey()
    {
        using TestRun run = new(static gem =>
            gem.DebugView(static _ => new DebugView("Garden", "Soil", "How wet the soil is"))
        );
        DebugViews views = run.Get<DebugViews>();

        views.Shown = "Garden.Soil";

        Assert.Equal("Garden.Soil", views.Shown);
    }

    [Fact]
    public void AnAssetTypeOfAGemLoadsFromAFile()
    {
        using TestRun run = new(static gem =>
            gem.Asset<Seed>().Provides(static _ => new FixedImporter<Seed>(".seed", new Seed("oak")))
        );
        AssetHandle<Seed> oak = run.WriteAsset<Seed>("Oak.seed", 7, string.Empty);

        Result<Seed> loaded = run.Wait(run.Get<Assets>().LoadAsync(oak, null, CancellationToken.None));

        Assert.Equal("oak", loaded.Value?.Tree);
    }

    [Theory]
    [InlineData(false, "Garden")]
    [InlineData(true, null)]
    public void AWindowOfAGemIsTheWindowOfTheAppUnlessTheRunIsHeadless(bool isHeadless, string? title)
    {
        TestProject project = new() { IsHeadless = isHeadless };

        using TestRun run = new(project, static gem => gem.Provides<IWindow>(static _ => new FakeWindow()));

        Assert.Equal(title, run.Get<App>().Window?.Title);
    }

    [Fact]
    public void TheAppLetsTheWindowGoWhenTheRunEnds()
    {
        TestRun run = new(static gem => gem.Provides<IWindow>(static _ => new FakeWindow()));
        App app = run.Get<App>();

        run.Dispose();

        Assert.Null(app.Window);
    }

    [Fact]
    public void AGemThatStartsIsLoggedWithItsName()
    {
        using TestRun run = new(static gem => gem.Provides(static _ => new Seed("oak")));

        Assert.Contains(run.Logged.Messages, static line => line.Contains("Started Gem1", StringComparison.Ordinal));
    }

    [Fact]
    public void AGemThatDidNotStartStartsInTheNextRunWhenTheReasonIsGone()
    {
        MemoryFileSystem files = new();
        using (new TestRun(new TestProject { Files = files }, RegisterPlot)) { }
        files.WriteText("Tests/Plot.txt", "oak");

        using TestRun second = new(new TestProject { Files = files }, RegisterPlot);

        Assert.Equal("oak", second.Get<Seed>().Tree);
    }

    [Fact]
    public void AGemThatStartsWithAProjectStopsAndStartsAgainAfterARestart()
    {
        List<string> steps = [];
        MemoryFileSystem files = new();
        using (TestRun first = new(new TestProject { Files = files }, gem => gem.Provides(_ => new Pump(steps))))
        {
            first.Get<App>().Restart();
        }

        using TestRun second = new(new TestProject { Files = files }, gem => gem.Provides(_ => new Pump(steps)));

        Assert.Equal(["started", "stopped", "started"], steps);
    }

    // A gem whose part reads a file of the project, and does not start without it.
    private static void RegisterPlot(GemDescription gem) =>
        gem.Provides(static services =>
        {
            Result<byte[]> read = services.Get<IFileSystem>().ReadBytes("Tests/Plot.txt");

            return read.Ok
                ? new Seed(Encoding.UTF8.GetString(read.Value))
                : throw new InvalidOperationException(read.Error);
        });

    private sealed class Seed(string tree) : IAsset<Seed>
    {
        public string Tree => tree;
    }

    private sealed class Pump : IDisposable
    {
        private readonly List<string> _steps;

        public Pump(List<string> steps)
        {
            _steps = steps;
            steps.Add("started");
        }

        public void Dispose() => _steps.Add("stopped");
    }

    private sealed class FakeWindow : IWindow
    {
        public string Title { get; set; } = "Garden";

        public AssetHandle<Icon> Icon { get; set; }

        public int Width => 640;

        public int Height => 480;

        public float DisplayScale => 1;

        public WindowHandle Handle => default;
    }
}
