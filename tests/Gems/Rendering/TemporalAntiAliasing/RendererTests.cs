using System.Drawing;
using System.Linq;
using System.Numerics;
using Magic.Graphics.Api;
using Magic.Graphics.Features;
using Magic.Graphics.Output;
using Magic.Graphics.Views;
using Magic.Testing;
using Xunit;

namespace Magic.TemporalAntiAliasing.Tests;

/// <summary>
/// The anti-aliasing over time: the offset of the picture in each frame, and the resolve of the frame with the history of
/// the frames before.
/// </summary>
public sealed class RendererTests
{
    [Fact]
    public void HardPixelsHaveNoJitter()
    {
        using RenderTestRun run = new();

        TemporalJitter? jitter = Renderer.RenderJitter(
            run.BeginFrame(),
            run.Graph,
            CreateViews(1) with
            {
                Filter = UpscalingFilter.Nearest,
            }
        );

        Assert.Null(jitter);
    }

    [Fact]
    public void TheJitterStaysInThePixel()
    {
        Vector2[] jitters = GetJitters(frames: 8, renderScale: 1);

        Assert.All(jitters, static jitter => Assert.InRange(Vector2.Abs(jitter).X, 0, 0.5f));
        Assert.All(jitters, static jitter => Assert.InRange(Vector2.Abs(jitter).Y, 0, 0.5f));
    }

    [Theory]
    [InlineData(1, 8)]
    [InlineData(0.5f, 32)]
    [InlineData(0.1f, 32)]
    public void TheJitterHasEightPointsForEachPixelOfTheOutput(float renderScale, int points)
    {
        Vector2[] jitters = GetJitters(frames: 64, renderScale);

        Assert.Equal(points, jitters.Distinct().Count());
    }

    [Theory]
    [InlineData(1, -1)]
    [InlineData(0.5f, -2)]
    [InlineData(0.1f, -2)]
    [InlineData(2, -1)]
    public void ASmallerPictureReadsSharperTextures(float renderScale, float mipBias)
    {
        using RenderTestRun run = new();

        TemporalJitter? jitter = Renderer.RenderJitter(run.BeginFrame(), run.Graph, CreateViews(renderScale));

        Assert.Equal(mipBias, jitter?.MipBias);
    }

    [Fact]
    public void TheFirstFrameStartsFromTheLitPicture()
    {
        using RenderTestRun run = new();

        Resolve(run, new Renderer(run.Assets), new(64, 32));

        Assert.Equal(1u, GetConstants(run).Reset);
    }

    [Fact]
    public void AFrameReadsTheHistoryThatTheFrameBeforeWrote()
    {
        using RenderTestRun run = new();
        Renderer renderer = new(run.Assets);
        Resolve(run, renderer, new(64, 32));
        GpuTexture written = GetConstants(run).OutHistory;

        Resolve(run, renderer, new(64, 32));

        ResolveTaaConstants constants = GetConstants(run);
        Assert.Equal((written, 0u), (constants.History, constants.Reset));
    }

    [Fact]
    public void AFrameAfterOneThatDidNotResolveStartsAgain()
    {
        using RenderTestRun run = new();
        Renderer renderer = new(run.Assets);
        Resolve(run, renderer, new(64, 32));
        run.BeginFrame();
        run.Present();

        Resolve(run, renderer, new(64, 32));

        Assert.Equal(1u, GetConstants(run).Reset);
    }

    [Theory]
    [InlineData(100, 50, 100, 50)]
    [InlineData(200, 40, 128, 40)]
    [InlineData(500, 500, 128, 64)]
    public void ThePictureGrowsToTheOutputButNoMoreThanTwoTimes(int width, int height, int toWidth, int toHeight)
    {
        using RenderTestRun run = new();

        Picture? picture = Resolve(run, new Renderer(run.Assets), new(width, height));

        Assert.Equal(new Size(toWidth, toHeight), picture?.Size);
    }

    [Fact]
    public void ThePictureIsWhatTheResolveWrites()
    {
        using RenderTestRun run = new();

        Picture? picture = Resolve(run, new Renderer(run.Assets), new(64, 32));

        Assert.True(Assert.Single(run.Api.Passes, IsResolve).Writes(picture?.Hdr ?? default));
    }

    [Theory]
    [InlineData(0, UpscalingFilter.Linear)]
    [InlineData(null, UpscalingFilter.Nearest)]
    public void ACaptureViewAndAViewOfHardPixelsKeepTheirPicture(int? captureOf, UpscalingFilter filter)
    {
        using RenderTestRun run = new();

        Picture? picture = Resolve(run, new Renderer(run.Assets), new(64, 32), captureOf, filter);

        Assert.Null(picture);
    }

    private static RenderViews CreateViews(float renderScale) =>
        new(1, new(64, 32), renderScale, UpscalingFilter.Linear);

    private static bool IsResolve(GpuPass pass) => pass.Name == "Resolve TAA";

    private static Vector2[] GetJitters(int frames, float renderScale)
    {
        using RenderTestRun run = new();
        Vector2[] jitters = new Vector2[frames];
        for (int i = 0; i < frames; i++)
        {
            jitters[i] =
                Renderer.RenderJitter(run.BeginFrame(), run.Graph, CreateViews(renderScale))?.Offset ?? default;
        }

        return jitters;
    }

    // Resolves and presents a frame of a view of 64 x 32 whose picture goes out at the size.
    private static Picture? Resolve(
        RenderTestRun run,
        Renderer renderer,
        Size outputSize,
        int? captureOf = null,
        UpscalingFilter filter = UpscalingFilter.Linear
    )
    {
        RenderView view = run.CreateView(new(64, 32)) with { OutputSize = outputSize, CaptureOf = captureOf };
        Picture lit = new(run.CreateTexture("Lit", view.Size), view.Size);
        Picture? picture = renderer.RenderResolve(
            run.BeginFrame(),
            run.Graph,
            new TaaInputs(run.CreateGBuffer(view), lit, CreateViews(1) with { Filter = filter })
        );
        run.Present();

        return picture;
    }

    private static ResolveTaaConstants GetConstants(RenderTestRun run) =>
        run.Api.GetConstants<ResolveTaaConstants>(run.Api.Passes.Single(IsResolve));
}
