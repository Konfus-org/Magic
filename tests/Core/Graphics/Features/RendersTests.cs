using Magic.Gem;
using Magic.Graphics.Api;
using Magic.Graphics.Features;
using Magic.Graphics.Graph;
using Magic.Graphics.Shaders;
using Magic.Graphics.Views;
using Magic.Testing;
using Xunit;

namespace Magic.Tests.Graphics.Features;

/// <summary>
/// The render features that gems register, as the frames of a run call them.
/// </summary>
/// <remarks>
/// Each test registers its features as a gem does, and draws the frames with the GPU in memory.
/// </remarks>
public sealed class RendersTests
{
    private const StringComparison Ordinal = StringComparison.Ordinal;

    [Fact]
    public void AFeatureThatThrowsDoesNotStopTheOthers()
    {
        FakeGraphicsApi api = new();
        using TestRun run = CreateRun(
            api,
            new Lines(),
            gem => gem.Provides(static _ => new Bad()).Render<Bad>(static _ => Throw),
            gem => gem.Provides(static _ => new Good()).Render<Good>(static _ => Fill)
        );

        run.Render(run.CreateNextFrame());

        Assert.Contains("Fill", api.Passes.GetNames());
    }

    [Fact]
    public void AFeatureThatThrowsIsLoggedWithItsGemAndItsReason()
    {
        Lines lines = new();
        using TestRun run = CreateRun(
            new FakeGraphicsApi(),
            lines,
            gem => gem.Provides(static _ => new Bad()).Render<Bad>(static _ => Throw)
        );

        run.Render(run.CreateNextFrame());

        string line = Assert.Single(lines.Messages, static line => line.Contains("stopped rendering", Ordinal));
        Assert.Contains("the lamp is broken", line, Ordinal);
    }

    [Fact]
    public void ThePassThatAFeatureLeftOpenWhenItThrewDoesNotRun()
    {
        FakeGraphicsApi api = new();
        using TestRun run = CreateRun(
            api,
            new Lines(),
            gem => gem.Provides(static _ => new Bad()).Render<Bad>(static _ => ThrowInPass)
        );

        run.Render(run.CreateNextFrame());

        Assert.DoesNotContain("Open", api.Passes.GetNames());
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2.9, 1)]
    [InlineData(3.1, 2)]
    public void AFeatureThatThrewRunsAgainAfterThreeSeconds(double sec, int runs)
    {
        int count = 0;
        using TestRun run = CreateRun(
            new FakeGraphicsApi(),
            new Lines(),
            gem => gem.Provides(static _ => new Bad()).Render<Bad>(_ => Count)
        );
        run.Render(run.CreateNextFrame(sec));

        run.Render(run.CreateNextFrame(sec));

        Assert.Equal(runs, count);

        void Count(in RenderFrame frame, RenderGraph graph)
        {
            count++;
            throw new InvalidOperationException("the lamp is broken.");
        }
    }

    [Fact]
    public void AFeatureRunsOneTimeForEachView()
    {
        List<int> views = [];
        using TestRun run = new(gem =>
            gem.Provides(static _ => new Cameras())
                .Render<Cameras, RenderViews>(static _ =>
                    static (in RenderFrame _, RenderGraph _) =>
                        new RenderViews(2, new(64, 32), 1, UpscalingFilter.Linear)
                )
                .Provides(static _ => new Good())
                .Render<Good, RenderViews>(
                    _ => (in RenderFrame frame, RenderGraph _, in RenderViews _) => views.Add(frame.View),
                    static inputs => inputs.Get<RenderViews>()
                )
        );

        run.Render(run.CreateNextFrame());

        Assert.Equal([0, 1], views);
    }

    [Fact]
    public void AFeatureWhoseInputNoGemMakesFailsTheFrameWithTheInput()
    {
        Lines lines = new();
        using TestRun run = CreateRun(
            new FakeGraphicsApi(),
            lines,
            gem =>
                gem.Provides(static _ => new Good())
                    .Render<Good, Lamp>(
                        static _ => (in RenderFrame _, RenderGraph _, in Lamp _) => { },
                        static inputs => inputs.Get<Lamp>()
                    )
        );

        run.Render(run.CreateNextFrame());

        Assert.Contains(lines.Messages, static line => line.Contains("lacks an input: It takes Lamp,", Ordinal));
    }

    [Fact]
    public void AFeatureFindsWhatAnotherMade()
    {
        Lamp? found = null;
        using TestRun run = new(
            gem =>
                gem.Provides(static _ => new Good())
                    .Render<Good, Found>(
                        _ => (in RenderFrame _, RenderGraph _, in Found input) => found = input.Lamp,
                        static inputs => new Found(inputs.Find<Lamp>())
                    ),
            gem =>
                gem.Provides(static _ => new Lamps())
                    .Render<Lamps, Lamp>(static _ => static (in RenderFrame _, RenderGraph _) => new Lamp(7))
        );

        run.Render(run.CreateNextFrame());

        Assert.Equal(new Lamp(7), found);
    }

    // A run with the GPU in memory, whose log goes to the lines.
    private static TestRun CreateRun(
        FakeGraphicsApi api,
        Lines lines,
        params ReadOnlySpan<Action<GemRegistration>> gems
    ) =>
        new([
            gem =>
                gem.Provides<IGraphicsApi>(_ => api)
                    .Provides<IShaderCompiler>(static _ => new FakeShaderCompiler())
                    .Provides(_ => lines),
            .. gems,
        ]);

    private static void Throw(in RenderFrame frame, RenderGraph graph) =>
        throw new InvalidOperationException("the lamp is broken.");

    private static void ThrowInPass(in RenderFrame frame, RenderGraph graph)
    {
        graph.Compute("Open", TestGpu.CreateEntry(), default, RenderStage.Output);
        throw new InvalidOperationException("the lamp is broken.");
    }

    private static void Fill(in RenderFrame frame, RenderGraph graph)
    {
        GpuBuffer rows = graph.GetBuffer(frame, new BufferDescription(new ResourceHandle<GpuBuffer>("Rows"), 16));
        graph.Compute("Fill", TestGpu.CreateEntry(), default, RenderStage.Output).Writes(rows).Dispatch(1);
    }

    private readonly record struct Lamp(int Id);

    private readonly record struct Found(Lamp? Lamp);

    private sealed class Bad;

    private sealed class Good;

    private sealed class Lamps;

    private sealed class Cameras;
}
