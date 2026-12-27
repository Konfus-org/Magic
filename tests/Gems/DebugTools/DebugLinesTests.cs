using System.Collections.Immutable;
using System.Diagnostics.Metrics;
using Magic.Ecs;
using Magic.Gem;
using Magic.Graphics.Output;
using Magic.Input;
using Magic.Media;
using Magic.Testing;
using Magic.Worlds;
using Xunit;
using IDebugUI = Magic.Debugging.IDebugUI;
using Metrics = Magic.Debugging.Metrics;

namespace Magic.DebugTools.Tests;

/// <summary>
/// The debug lines that the gem has the debug UI show at the end of a frame.
/// </summary>
public sealed class DebugLinesTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheKeyShowsAndHidesTheLineOfTheFrameRate(bool isShown)
    {
        FakeInput input = new();
        using TestRun run = new(gem => gem.Provides<IInput>(_ => input), ProvideUI, Registration.Register);
        run.Get<DebugToolsSettings>().IsFrameRateShown = isShown;
        input.Press(run.Get<DebugToolsSettings>().FrameRateKey);

        run.LateUpdate(run.CreateNextFrame());

        Assert.Equal(!isShown, run.Get<DebugToolsSettings>().IsFrameRateShown);
    }

    [Fact]
    public void TheKeyDoesNothingWhileTheDebugUIIsHidden()
    {
        FakeInput input = new();
        using TestRun run = new(gem => gem.Provides<IInput>(_ => input), ProvideUI, Registration.Register);
        run.Get<IDebugUI>().IsEnabled = false;
        input.Press(run.Get<DebugToolsSettings>().FrameRateKey);

        run.LateUpdate(run.CreateNextFrame());

        Assert.False(run.Get<DebugToolsSettings>().IsFrameRateShown);
    }

    [Fact]
    public void TheDebugViewThatShowsIsNamed()
    {
        using TestRun run = new(ProvideUI, Registration.Register);
        run.Get<DebugViews>().Shown = "Output.Depth";

        run.LateUpdate(run.CreateNextFrame());

        Assert.Equal(["View: Output.Depth"], GetLines(run));
    }

    [Fact]
    public void AnotherDebugViewIsNamedInPlaceOfTheOneBefore()
    {
        using TestRun run = new(ProvideUI, Registration.Register);
        run.Get<DebugViews>().Shown = "Output.Depth";
        run.LateUpdate(run.CreateNextFrame());
        run.Get<DebugViews>().Shown = "Output.Normals";

        run.LateUpdate(run.CreateNextFrame());

        Assert.Equal(["View: Output.Depth", "View: Output.Normals"], GetLines(run));
    }

    [Fact]
    public void TheFinishedPictureHasNoLine()
    {
        using TestRun run = new(ProvideUI, Registration.Register);
        run.Get<DebugViews>().Shown = "Output.Depth";
        run.LateUpdate(run.CreateNextFrame());
        run.Get<DebugViews>().Shown = DebugViews.Final;

        run.LateUpdate(run.CreateNextFrame());

        Assert.Single(GetLines(run));
    }

    [Fact]
    public void NothingShowsWhileTheDebugUIIsHidden()
    {
        using TestRun run = new(ProvideUI, Registration.Register);
        run.Get<IDebugUI>().IsEnabled = false;
        run.Get<DebugViews>().Shown = "Output.Depth";

        run.LateUpdate(run.CreateNextFrame());

        Assert.Empty(GetLines(run));
    }

    [Fact]
    public void TheLineOfTheFrameRateComesAfterHalfASecond()
    {
        using TestRun run = CreateRunWithFrameRate();
        run.LateUpdate(run.CreateNextFrame());
        run.Time.Advance(TimeSpan.FromSeconds(0.5));

        run.LateUpdate(run.CreateNextFrame());

        Assert.StartsWith("FPS:", Assert.Single(GetLines(run)), StringComparison.Ordinal);
    }

    [Fact]
    public void TheLineOfTheFrameRateDoesNotComeBeforeHalfASecond()
    {
        using TestRun run = CreateRunWithFrameRate();
        run.LateUpdate(run.CreateNextFrame());
        run.Time.Advance(TimeSpan.FromSeconds(0.499));

        run.LateUpdate(run.CreateNextFrame());

        Assert.Empty(GetLines(run));
    }

    [Fact]
    public void TheLineOfTheFrameRateStaysTheSameUntilTheNextHalfSecond()
    {
        using TestRun run = CreateRunWithFrameRate();
        using Meter meter = run.Get<Metrics>().CreateMeter("Test");
        Histogram<double> frames = meter.CreateHistogram<double>(Metrics.RenderFrameDuration);
        run.LateUpdate(run.CreateNextFrame());
        run.Time.Advance(TimeSpan.FromSeconds(0.5));
        run.LateUpdate(run.CreateNextFrame());
        frames.Record(0.01);
        run.Time.Advance(TimeSpan.FromSeconds(0.4));

        run.LateUpdate(run.CreateNextFrame());

        Assert.Equal(GetLines(run)[0], GetLines(run)[1]);
    }

    [Fact]
    public void TheLineOfTheFrameRateIsReadAgainAfterTheNextHalfSecond()
    {
        using TestRun run = CreateRunWithFrameRate();
        using Meter meter = run.Get<Metrics>().CreateMeter("Test");
        Histogram<double> frames = meter.CreateHistogram<double>(Metrics.RenderFrameDuration);
        run.LateUpdate(run.CreateNextFrame());
        run.Time.Advance(TimeSpan.FromSeconds(0.5));
        run.LateUpdate(run.CreateNextFrame());
        frames.Record(0.01);
        run.Time.Advance(TimeSpan.FromSeconds(0.5));

        run.LateUpdate(run.CreateNextFrame());

        Assert.StartsWith("FPS: 2 (10.0 ms)", GetLines(run)[1], StringComparison.Ordinal);
    }

    [Fact]
    public void ALineThatWasHiddenComesBackOnlyAfterHalfASecond()
    {
        using TestRun run = CreateRunWithFrameRate();
        run.LateUpdate(run.CreateNextFrame());
        run.Time.Advance(TimeSpan.FromSeconds(0.5));
        run.Get<IDebugUI>().IsEnabled = false;
        run.LateUpdate(run.CreateNextFrame());
        run.Get<IDebugUI>().IsEnabled = true;

        run.LateUpdate(run.CreateNextFrame());

        Assert.Empty(GetLines(run));
    }

    [Fact]
    public void ALoadShowsWhatLoadsAndItsStep()
    {
        EndlessLoad load = new();
        using TestRun run = new(
            FakeEcs.Register,
            gem => gem.Provides(_ => new FixedImporter<Domain>(".domain", new Domain())).Provides(_ => load),
            ProvideUI,
            Registration.Register
        );
        AssetHandle<Domain> yard = run.WriteAsset<Domain>("Yard.domain", 2, string.Empty);
        _ = run.Get<World>().OpenAsync(yard, null, CancellationToken.None);
        run.UpdateUntil(() => load.IsWaitedFor);

        run.LateUpdate(run.CreateNextFrame());

        Assert.Equal([$"Loading {TestRun.ProjectFolder}/Yard.domain...", "    Preparing 0 entities..."], GetLines(run));
    }

    // A run whose settings show the line of the frame rate.
    private static TestRun CreateRunWithFrameRate()
    {
        TestRun run = new(ProvideUI, Registration.Register);
        run.Get<DebugToolsSettings>().IsFrameRateShown = true;

        return run;
    }

    private static void ProvideUI(GemDescription gem) =>
        gem.Provides<IDebugUI>(static _ => new FakeDebugUI())
            .DebugView(static _ => new DebugView("Output", "Depth", "How far each pixel is."))
            .DebugView(static _ => new DebugView("Output", "Normals", "Where each pixel faces."));

    private static IReadOnlyList<string> GetLines(TestRun run) => Assert.IsType<FakeDebugUI>(run.Get<IDebugUI>()).Lines;

    // Prepares a domain for ever, so that a world that opens one goes on loading.
    private sealed class EndlessLoad : IHookIntoDomainLoading
    {
        public bool IsWaitedFor { get; private set; }

        public Task OnDomainLoadingAsync(ImmutableArray<ImmutableArray<IComponent>> entities, CancellationToken cancel)
        {
            IsWaitedFor = true;

            return new TaskCompletionSource().Task;
        }
    }
}
