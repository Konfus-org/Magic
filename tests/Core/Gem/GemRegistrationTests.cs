using System.Text;
using Magic.CLI;
using Magic.Files;
using Magic.Gem;
using Magic.Graphics.Api;
using Magic.Graphics.Output;
using Magic.Graphics.Shaders;
using Magic.Media;
using Magic.Platform;
using Magic.Scripting;
using Magic.Testing;
using Magic.Utils;
using Magic.Worlds;
using Xunit;

namespace Magic.Tests.Gem;

/// <summary>
/// What a run does with each thing that a gem registers.
/// </summary>
public sealed class GemRegistrationTests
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
        using TestRun run = new(RegisterSoil);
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

        using TestRun run = new(
            project,
            static gem => gem.Provides<IWindow>(static _ => new FakeWindow(default) { Title = "Garden" })
        );

        Assert.Equal(title, run.Get<App>().Window?.Title);
    }

    [Fact]
    public void TheAppLetsTheWindowGoWhenTheRunEnds()
    {
        TestRun run = new(static gem => gem.Provides<IWindow>(static _ => new FakeWindow(default)));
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
            App app = first.Get<App>();
            app.Restart();

            // The host runs a run until its lifetime ends, and then starts the next one.
            first.UpdateUntil(() => app.Lifetime.IsCancellationRequested);
        }

        using TestRun second = new(new TestProject { Files = files }, gem => gem.Provides(_ => new Pump(steps)));

        Assert.Equal(["started", "stopped", "started"], steps);
    }

    [Fact]
    public void AScriptOfTheSecondRunTakesThePartOfTheSecondRunInItsConstructor()
    {
        TestRun first = new(RegisterDebtor);
        CreateDebtor(first);
        first.Dispose();
        using TestRun second = new(RegisterDebtor);

        Debtor made = CreateDebtor(second);

        Assert.Same(second.Get<Lender>(), made.Lender);
    }

    [Fact]
    public void ACommandOfAGemGoesWhenTheRunEnds()
    {
        List<string> calls = [];
        TestRun run = new(gem => gem.Command(_ => CreateWater(calls)));
        Commands commands = run.Get<Commands>();
        run.Dispose();

        Enter(run, commands, "water");

        Assert.Empty(calls);
    }

    [Fact]
    public void ACommandOfAGemRunsOneTimeInTheNextRun()
    {
        List<string> calls = [];
        MemoryFileSystem files = new();
        using (new TestRun(new TestProject { Files = files }, Register)) { }
        using TestRun second = new(new TestProject { Files = files }, Register);

        Enter(second, second.Get<Commands>(), "water");

        Assert.Equal(["water"], calls);

        void Register(GemRegistration gem) => gem.Command(_ => CreateWater(calls));
    }

    [Fact]
    public void ADebugViewOfAGemGoesWhenTheRunEnds()
    {
        TestRun run = new(RegisterSoil);
        DebugViews views = run.Get<DebugViews>();

        run.Dispose();

        Assert.DoesNotContain(views.All, static view => view.Key == "Garden.Soil");
    }

    [Fact]
    public void ADebugViewOfAGemIsThereOneTimeInTheNextRun()
    {
        MemoryFileSystem files = new();
        using (new TestRun(new TestProject { Files = files }, RegisterSoil)) { }

        using TestRun second = new(new TestProject { Files = files }, RegisterSoil);

        Assert.Single(second.Get<DebugViews>().All, static view => view.Key == "Garden.Soil");
    }

    [Fact]
    public void ARenderFeatureOfAGemGoesWhenTheRunEnds()
    {
        FakeRenderer painter = new();
        TestRun run = CreateDrawingRun(new MemoryFileSystem(), painter);
        Frame frame = run.CreateNextFrame();
        run.LateUpdate(frame);
        run.Dispose();

        run.Render(frame);

        Assert.Empty(painter.Views);
    }

    [Fact]
    public void ARenderFeatureOfAGemRunsOneTimeInAFrameOfTheNextRun()
    {
        FakeRenderer painter = new();
        MemoryFileSystem files = new();
        using (CreateDrawingRun(files, painter)) { }
        using TestRun second = CreateDrawingRun(files, painter);
        Frame frame = second.CreateNextFrame();
        second.LateUpdate(frame);

        second.Render(frame);

        Assert.Single(painter.Views);
    }

    [Fact]
    public void AnAssetOfAGemThatIsNotInTheNextRunFailsWithItsType()
    {
        MemoryFileSystem files = new();
        using (
            TestRun first = new(
                new TestProject { Files = files },
                static gem => gem.Asset<Seed>().Provides(static _ => new FixedImporter<Seed>(".seed", new Seed("oak")))
            )
        )
        {
            first.WriteAsset<Seed>("Oak.seed", 7, string.Empty);
        }

        using TestRun second = new(new TestProject { Files = files });

        Result<object> loaded = second.Wait(second.Get<Assets>().LoadAsync(7, null, CancellationToken.None));

        Assert.Contains("Tests/Oak.seed is a Seed", loaded.Error, StringComparison.Ordinal);
    }

    // A run with a GPU in memory whose gem paints each view.
    private static TestRun CreateDrawingRun(MemoryFileSystem files, FakeRenderer painter) =>
        new(
            new TestProject { Files = files },
            FakeEcs.Register,
            static gem =>
                gem.Provides<IGraphicsApi>(static _ => new FakeGraphicsApi { Window = new(64, 32) })
                    .Provides<IShaderCompiler>(static _ => new FakeShaderCompiler()),
            painter.Register
        );

    private static void RegisterSoil(GemRegistration gem) =>
        gem.DebugView(static _ => new DebugView("Garden", "Soil", "How wet the soil is"));

    private static Command CreateWater(List<string> calls) =>
        new(
            "water",
            "Waters the garden",
            _ =>
            {
                calls.Add("water");

                return Command.Done;
            }
        );

    private static void Enter(TestRun run, Commands commands, string line) =>
        run.Wait(commands.RunAsync(line, CancellationToken.None));

    // A gem whose part reads a file of the project, and does not start without it.
    private static void RegisterPlot(GemRegistration gem) =>
        gem.Provides(static services =>
        {
            Result<byte[]> read = services.Get<IFileSystem>().ReadBytes("Tests/Plot.txt");

            return read.Ok
                ? new Seed(Encoding.UTF8.GetString(read.Value))
                : throw new InvalidOperationException(read.Error);
        });

    private static void RegisterDebtor(GemRegistration gem) =>
        gem.Provides(static _ => new Lender()).Script(static services => new Debtor(services.Get<Lender>()));

    private static Debtor CreateDebtor(TestRun run) =>
        run.Get<ScriptTypes>().Find(nameof(Debtor)).Value?.Create() as Debtor
        ?? throw new InvalidOperationException("The run made no debtor.");

    private sealed class Lender;

    private sealed class Debtor(Lender lender) : IScript
    {
        public Lender Lender => lender;
    }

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
}
