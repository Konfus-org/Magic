using System.Collections.Immutable;
using Magic.Ecs;
using Magic.Gem;
using Magic.Graphics.Output;
using Magic.Input;
using Magic.Media;
using Magic.Testing;
using Magic.Worlds;
using Xunit;
using IDebugUI = Magic.Debugging.IDebugUI;

namespace Magic.DebugTools.Tests;

/// <summary>
/// The debug lines that the gem has the debug UI show at the end of a frame.
/// </summary>
[Collection<ArchWorlds>]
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
    public void ALoadShowsWhatLoadsAndItsStep()
    {
        EndlessLoad load = new();
        using TestRun run = new(
            ArchEcs.Registration.Register,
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
