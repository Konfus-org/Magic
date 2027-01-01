using System.Linq;
using System.Numerics;
using Magic.DeferredRendering.Culling;
using Magic.Graphics.Api;
using Magic.Graphics.Features;
using Magic.Graphics.Views;
using Magic.Graphics.Worlds;
using Magic.Testing;
using Xunit;

namespace Magic.SkyOcclusion.Tests;

/// <summary>
/// The heights of the world around the camera, drawn from above, and the part of the sky that each pixel sees over
/// them.
/// </summary>
/// <remarks>
/// The map of each test is 64 texels across for 128 meters, so a texel is 2 meters. It stays from frame to frame, and
/// draws again when the world in it changed or the camera moved far. The horizons of a map have 4 strips of rows.
/// </remarks>
public sealed class RendererTests
{
    [Fact]
    public void ANewMapDrawsTheWorldFromAbove()
    {
        using RenderTestRun run = new();

        AuxiliaryViews? views = Render(run, Create(run), CreateWorld(run));

        Assert.Equal(1, views?.ClipFromWorld.Length);
    }

    [Fact]
    public void AMapThatWasDrawnIsNotDrawnAgain()
    {
        using RenderTestRun run = new();
        Renderer renderer = Create(run);
        GpuWorld world = CreateWorld(run);
        Render(run, renderer, world);

        AuxiliaryViews? views = Render(run, renderer, world);

        Assert.Equal(0, views?.ClipFromWorld.Length);
    }

    [Theory]
    [InlineData(15.5f, 0)]
    [InlineData(16, 1)]
    public void AMapDrawsAgainWhenTheCameraMovedTheRedrawDistance(float distance, int count)
    {
        using RenderTestRun run = new();
        Renderer renderer = Create(run);
        GpuWorld world = CreateWorld(run);
        Render(run, renderer, world);

        AuxiliaryViews? views = Render(run, renderer, world, new Vector3(distance, 0, 0));

        Assert.Equal(count, views?.ClipFromWorld.Length);
    }

    [Theory]
    [InlineData(63, 0, 1)]
    [InlineData(65, 0, 0)]
    [InlineData(0, 63, 1)]
    [InlineData(0, 65, 0)]
    public void AMapDrawsAgainForAMoveInIt(float x, float z, int count)
    {
        using RenderTestRun run = new();
        Renderer renderer = Create(run);
        GpuWorld world = CreateWorld(run);
        Render(run, renderer, world);

        AuxiliaryViews? views = Render(run, renderer, Move(world, new Vector3(x, 0, z)));

        Assert.Equal(count, views?.ClipFromWorld.Length);
    }

    [Fact]
    public void AMapDrawsAgainForANewInstance()
    {
        using RenderTestRun run = new();
        Renderer renderer = Create(run);
        GpuWorld world = CreateWorld(run);
        Render(run, renderer, world);

        AuxiliaryViews? views = Render(run, renderer, world with { InstanceCount = 2 });

        Assert.Equal(1, views?.ClipFromWorld.Length);
    }

    [Fact]
    public void AMapDrawsAgainWhenTheInstancesWereMadeAgain()
    {
        using RenderTestRun run = new();
        Renderer renderer = Create(run);
        GpuWorld world = CreateWorld(run);
        Render(run, renderer, world);

        // A model, or the file of a material or a texture that the instances draw with, changed.
        AuxiliaryViews? views = Render(run, renderer, world with { InstancesVersion = 1 });

        Assert.Equal(1, views?.ClipFromWorld.Length);
    }

    [Fact]
    public void AMapDrawsAgainAtANewSize()
    {
        using RenderTestRun run = new();
        SkyOcclusionSettings settings = CreateSettings();
        Renderer renderer = new(settings, run.Assets);
        GpuWorld world = CreateWorld(run);
        Render(run, renderer, world);
        settings.Size = 32;

        Render(run, renderer, world);

        GpuPass draw = Assert.Single(run.Api.Passes, static pass => pass.Name == "Bake horizons");
        GpuTexture heights = GetConstants(run, draw).Heights;
        Assert.Equal(32, run.Api.GetDescription(heights).Width);
    }

    [Theory]
    [InlineData(0, 8)]
    [InlineData(-4, 8)]
    [InlineData(100, 128)]
    [InlineData(int.MaxValue, 8192)]
    public void TheSizeOfTheMapIsAPowerOfTwoThatTheGpuCanMake(int asked, int size)
    {
        using RenderTestRun run = new();
        SkyOcclusionSettings settings = CreateSettings();
        settings.Size = asked;

        Render(run, new Renderer(settings, run.Assets), CreateWorld(run));

        GpuPass bake = Assert.Single(run.Api.Passes, static pass => pass.Name == "Bake horizons");
        Assert.Equal(size, run.Api.GetDescription(GetConstants(run, bake).Heights).Width);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void AMapWithNoExtentCoversAMetre(float extent)
    {
        using RenderTestRun run = new();
        SkyOcclusionSettings settings = CreateSettings();
        settings.Extent = extent;

        Render(run, new Renderer(settings, run.Assets), CreateWorld(run));

        GpuPass bake = Assert.Single(run.Api.Passes, static pass => pass.Name == "Bake horizons");
        Assert.Equal(1, GetConstants(run, bake).InverseExtent);
    }

    [Fact]
    public void ACaptureViewDrawsNoMapOfItsOwn()
    {
        using RenderTestRun run = new();
        SkyOcclusionViewInputs input = new(run.CreateView(new(64, 32)) with { CaptureOf = 0 }, CreateWorld(run));

        AuxiliaryViews? views = Create(run).RenderTopView(run.BeginFrame(), run.Graph, input);

        Assert.Equal(0, views?.ClipFromWorld.Length);
    }

    [Fact]
    public void ACaptureViewReadsTheMapOfItsCamera()
    {
        using RenderTestRun run = new();
        Renderer renderer = Create(run);
        GpuWorld world = CreateWorld(run);
        RenderFrame frame = run.BeginFrame();
        Record(run, renderer, frame, world);
        Record(run, renderer, frame.ForView(1), world, captureOf: 0);

        run.Present();

        GpuPass[] passes = [.. run.Api.Passes.Where(static pass => pass.Name == "Write screen visibility")];
        Assert.Equal(GetScreenOcclusion(run, passes[0]).Heights, GetScreenOcclusion(run, passes[1]).Heights);
    }

    [Fact]
    public void ACaptureViewSeesTheWholeSkyWhenItsCameraDidNotDraw()
    {
        using RenderTestRun run = new();
        Renderer renderer = Create(run);
        GpuWorld world = CreateWorld(run);
        Render(run, renderer, world);
        Record(run, renderer, run.BeginFrame(view: 1), world, captureOf: 0);

        run.Present();

        Assert.Empty(run.Api.Passes.GetNames());
    }

    [Fact]
    public void AMapStaysAtWholeTexelsOfTheWorld()
    {
        using RenderTestRun run = new();

        Render(run, Create(run), CreateWorld(run), new Vector3(10.3f, 0, -3.7f));

        GpuPass bake = Assert.Single(run.Api.Passes, static pass => pass.Name == "Bake horizons");
        Assert.Equal(new Vector2(10 - 64, -4 - 64), GetConstants(run, bake).WorldMin);
    }

    [Theory]
    [InlineData(-64, -64, -1, -1)]
    [InlineData(64, 32, 1, 0.5f)]
    public void TheViewFromAboveShowsTheExtentOfTheMap(float x, float z, float clipX, float clipY)
    {
        using RenderTestRun run = new();

        AuxiliaryViews? views = Render(run, Create(run), CreateWorld(run));

        Vector4 clip = Vector4.Transform(new Vector4(x, 0, z, 1), views?.ClipFromWorld.Span[0] ?? default);
        Assert.Equal(new Vector2(clipX, clipY), new Vector2(clip.X, clip.Y) / clip.W);
    }

    [Fact]
    public void ANewMapBakesAllItsHorizonsAtOnce()
    {
        using RenderTestRun run = new();

        Render(run, Create(run), CreateWorld(run));

        Assert.Equal([(0u, 64u)], GetBakedRows(run));
    }

    [Fact]
    public void AMoveBakesTheHorizonsAgainAStripInEachFrame()
    {
        using RenderTestRun run = new();
        Renderer renderer = Create(run);
        GpuWorld world = CreateWorld(run);
        Render(run, renderer, world);
        GpuWorld moved = Move(world, Vector3.Zero);
        List<(uint First, uint Rows)> baked = [];

        for (int i = 0; i < 5; i++)
        {
            Render(run, renderer, moved);
            baked.AddRange(GetBakedRows(run));
        }

        Assert.Equal([(0, 16), (16, 16), (32, 16), (48, 16)], baked);
    }

    [Fact]
    public void OnlyTheFirstDrawOfTheHeightsClearsThem()
    {
        using RenderTestRun run = new();
        GpuWorld world = run.CreateWorld(
            RenderTestRun.CreateBatch(BatchPhase.Transparent),
            RenderTestRun.CreateBatch(BatchPhase.Opaque),
            RenderTestRun.CreateBatch(BatchPhase.Masked)
        );

        Render(run, Create(run), world);

        // The heights of everything, then those of the solid surfaces.
        Assert.Equal(
            [
                ("Draw heights", TargetLoad.Clear),
                ("Draw masked heights", TargetLoad.Keep),
                ("Draw heights", TargetLoad.Clear),
                ("Draw masked heights", TargetLoad.Keep),
            ],
            run.Api.Passes.Where(static pass => pass.Kind == GpuPassKind.Draw)
                .OrderBy(static pass => pass.Constants.Y)
                .Select(static pass => (pass.Name, pass.Targets.Depth?.Load ?? default))
        );
    }

    [Fact]
    public void AWorldWithNoBatchClearsTheHeights()
    {
        using RenderTestRun run = new();

        Render(run, Create(run), run.CreateWorld());

        Assert.Equal(2, run.Api.Passes.GetNames().Count(static name => name == "Clear heights"));
    }

    [Fact]
    public void ThePartOfTheSkyIsAtHalfTheSizeOfTheViewRoundedUp()
    {
        using RenderTestRun run = new();
        Renderer renderer = Create(run);
        Record(run, renderer, run.BeginFrame(), CreateWorld(run), size: new(65, 33));

        run.Present();

        GpuPass pass = Assert.Single(run.Api.Passes, static pass => pass.Name == "Write screen visibility");
        TextureDescription half = run.Api.GetDescription(GetScreenOcclusion(run, pass).ScreenVisibility);
        Assert.Equal((33, 17), (half.Width, half.Height));
    }

    [Fact]
    public void NoSurfaceIsOccludedWhileAShaderBuilds()
    {
        using RenderTestRun run = new();
        run.Api.ShaderStates["BakeHorizons"] = GpuState.Loading;

        Render(run, Create(run), CreateWorld(run));

        Assert.Empty(run.Api.Passes.GetNames());
    }

    private static SkyOcclusionSettings CreateSettings() =>
        new()
        {
            Size = 64,
            Extent = 128,
            RedrawDistance = 16,
        };

    private static Renderer Create(RenderTestRun run) => new(CreateSettings(), run.Assets);

    private static GpuWorld CreateWorld(RenderTestRun run) =>
        run.CreateWorld(RenderTestRun.CreateBatch(BatchPhase.Opaque));

    // The world after one move of an instance at the place.
    private static GpuWorld Move(in GpuWorld world, Vector3 place) =>
        world with
        {
            MovedVersion = world.MovedVersion + 1,
            MovedMin = place,
            MovedMax = place,
        };

    // Records and presents a frame of the camera, whose passes the GPU keeps.
    private static AuxiliaryViews? Render(
        RenderTestRun run,
        Renderer renderer,
        in GpuWorld world,
        Vector3 position = default
    )
    {
        AuxiliaryViews? views = Record(run, renderer, run.BeginFrame(), world, position);
        run.Present();

        return views;
    }

    private static AuxiliaryViews? Record(
        RenderTestRun run,
        Renderer renderer,
        in RenderFrame frame,
        in GpuWorld world,
        Vector3 position = default,
        int? captureOf = null,
        System.Drawing.Size? size = null
    )
    {
        RenderView view = run.CreateView(size ?? new(64, 32), position) with { CaptureOf = captureOf };
        AuxiliaryViews? views = renderer.RenderTopView(frame, run.Graph, new SkyOcclusionViewInputs(view, world));
        renderer.RenderOcclusion(
            frame,
            run.Graph,
            new SkyOcclusionSurfaceInputs(run.CreateGBuffer(view), world, views ?? default, run.CreateDraws(world))
        );

        return views;
    }

    // The first row and the count of rows of each bake of the horizons.
    private static IEnumerable<(uint First, uint Rows)> GetBakedRows(RenderTestRun run) =>
        run
            .Api.Passes.Where(static pass => pass.Name == "Bake horizons")
            .Select(static pass => (pass.Constants.Y, pass.LastCommand.Y));

    private static SkyOcclusionConstants GetConstants(RenderTestRun run, in GpuPass pass) =>
        run.Api.GetConstants<SkyOcclusionConstants>(pass);

    private static SkyOcclusionConstants GetScreenOcclusion(RenderTestRun run, in GpuPass pass) =>
        run.Api.GetRows<SkyOcclusionConstants>(run.Api.GetConstants<ScreenVisibilityConstants>(pass).Occlusion.Id)[0];
}
