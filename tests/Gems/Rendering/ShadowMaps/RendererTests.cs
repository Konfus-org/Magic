using System.Linq;
using System.Numerics;
using Magic.DeferredRendering;
using Magic.DeferredRendering.Culling;
using Magic.Graphics.Api;
using Magic.Graphics.Features;
using Magic.Graphics.Views;
using Magic.Graphics.Worlds;
using Magic.Testing;
using Xunit;

namespace Magic.ShadowMaps.Tests;

/// <summary>
/// The shadow maps of the point, spot and rect lights, which stay from frame to frame and draw again only when what they
/// hold changed.
/// </summary>
public sealed class RendererTests
{
    // The bit of the flags of a light that casts shadows.
    private const uint ShadowsBit = 1;

    [Fact]
    public void APointLightHasAViewForEachFaceOfItsCube()
    {
        using RenderTestRun run = new();

        CasterViews? views = Render(run, Create(run), CreateWorld(run), [CreatePoint()]);

        Assert.Equal(6, views?.ClipFromWorld.Length);
    }

    [Fact]
    public void ASpotLightHasOneView()
    {
        using RenderTestRun run = new();

        CasterViews? views = Render(run, Create(run), CreateWorld(run), [CreateSpot()]);

        Assert.Equal(1, views?.ClipFromWorld.Length);
    }

    [Fact]
    public void ALightThatCastsNoShadowHasNoView()
    {
        using RenderTestRun run = new();

        CasterViews? views = Render(run, Create(run), CreateWorld(run), [CreateSpot() with { Flags = 0 }]);

        Assert.Equal(0, views?.ClipFromWorld.Length);
    }

    [Fact]
    public void AWorldWithNoCasterHasNoView()
    {
        using RenderTestRun run = new();
        GpuWorld world = run.CreateWorld(RenderTestRun.CreateBatch(BatchPhase.Opaque) with { CastsShadows = false });

        CasterViews? views = Render(run, Create(run), world, [CreateSpot()]);

        Assert.Equal(0, views?.ClipFromWorld.Length);
    }

    [Fact]
    public void OnlyTheFirstLightsOfEachKindHaveAMap()
    {
        using RenderTestRun run = new();
        LightShadowSettings limits = new() { MaxPointMaps = 1, MaxSpotMaps = 2 };

        CasterViews? views = Render(
            run,
            Create(run, limits: limits),
            CreateWorld(run),
            [CreatePoint(), CreatePoint(), CreateSpot(), CreateSpot(), CreateSpot()]
        );

        Assert.Equal(6 + 2, views?.ClipFromWorld.Length);
    }

    [Fact]
    public void TheViewsOfTheLightsComeAfterThoseOfTheOtherCasters()
    {
        using RenderTestRun run = new();
        Matrix4x4 taken = Matrix4x4.CreateScale(3);
        CasterViews casters = new(new[] { taken }, new GpuFrustum[1], new float[] { 7 });

        CasterViews? views = Render(run, Create(run), CreateWorld(run), [CreateSpot()], casters);

        Assert.Equal((taken, 7f), (views?.ClipFromWorld.Span[0], views?.TexelSizes.Span[0]));
    }

    [Fact]
    public void AMapDrawsTheListOfItsViewAfterThoseOfTheOtherCasters()
    {
        using RenderTestRun run = new();
        CasterViews casters = new(new Matrix4x4[3], new GpuFrustum[3], new float[3]);

        Render(run, Create(run), CreateWorld(run), [CreateSpot()], casters);

        // The world has one draw, whose arguments are 20 bytes in each list. The lists of the casters begin at 2.
        GpuPass draw = Assert.Single(GetMapDraws(run));
        Assert.Equal((2ul + 3) * 20, draw.LastCommand.Offset);
    }

    [Fact]
    public void EachKindOfLightHasTheMapSizeOfItsSetting()
    {
        using RenderTestRun run = new();
        ShadowMapsSettings settings = new() { PointMapSize = 100, SpotMapSize = 200 };

        Render(run, Create(run, settings), CreateWorld(run), [CreatePoint(), CreateSpot()]);

        Assert.Equal(
            [100, 100, 100, 100, 100, 100, 200],
            GetMapDraws(run).Select(pass => run.Api.GetDescription(pass.Targets.Depth?.Texture ?? default).Width)
        );
    }

    [Fact]
    public void AMapThatWasDrawnIsNotDrawnAgain()
    {
        using RenderTestRun run = new();
        Renderer renderer = Create(run);
        GpuWorld world = CreateWorld(run);
        Render(run, renderer, world, [CreateSpot()]);

        Render(run, renderer, world, [CreateSpot()]);

        Assert.Empty(GetMapDraws(run));
    }

    [Fact]
    public void AMapThatIsNotDrawnAgainStillShadowsItsLight()
    {
        using RenderTestRun run = new();
        Renderer renderer = Create(run);
        GpuWorld world = CreateWorld(run);
        Render(run, renderer, world, [CreateSpot()]);
        GpuTexture map = GetMapDraws(run).Single().Targets.Depth?.Texture ?? default;

        Render(run, renderer, world, [CreateSpot()]);

        Assert.Equal(map, GetFaces(run)[0]);
    }

    [Fact]
    public void AMapDrawsAgainWhenItsLightMoves()
    {
        using RenderTestRun run = new();
        Renderer renderer = Create(run);
        GpuWorld world = CreateWorld(run);
        Render(run, renderer, world, [CreateSpot()]);

        Render(run, renderer, world, [CreateSpot() with { PositionRadius = Vector4.UnitX }]);

        Assert.Single(GetMapDraws(run));
    }

    [Fact]
    public void AMapDrawsAgainWhenTheInstancesWereMadeAgain()
    {
        using RenderTestRun run = new();
        Renderer renderer = Create(run);
        GpuWorld world = CreateWorld(run);
        Render(run, renderer, world, [CreateSpot()]);

        // A model, or the file of a material or a texture that the instances draw with, changed.
        Render(run, renderer, world with { InstancesVersion = 1 }, [CreateSpot()]);

        Assert.Single(GetMapDraws(run));
    }

    [Fact]
    public void AMapDrawsAgainAfterAFlush()
    {
        using RenderTestRun run = new();
        Renderer renderer = Create(run);
        GpuWorld world = CreateWorld(run);
        Render(run, renderer, world, [CreateSpot()]);
        run.Flush();

        Render(run, renderer, world, [CreateSpot()]);

        Assert.Single(GetMapDraws(run));
    }

    [Theory]
    [InlineData(9, 1)]
    [InlineData(11, 0)]
    public void AMapDrawsAgainForAMoveInTheRangeOfItsLight(float x, int draws)
    {
        using RenderTestRun run = new();
        Renderer renderer = Create(run);
        GpuWorld world = CreateWorld(run);
        Render(run, renderer, world, [CreateSpot()]);
        GpuWorld moved = world with
        {
            MovedVersion = 1,
            MovedMin = new Vector3(x, 0, 0),
            MovedMax = new Vector3(x + 1, 1, 1),
        };

        Render(run, renderer, moved, [CreateSpot()]);

        Assert.Equal(draws, GetMapDraws(run).Count());
    }

    [Fact]
    public void AMapDrawsAgainAfterMovesWhosePlaceIsNotKnown()
    {
        using RenderTestRun run = new();
        Renderer renderer = Create(run);
        GpuWorld world = CreateWorld(run);
        Render(run, renderer, world, [CreateSpot()]);
        // Two moves, and the box is only of the last one, which is far.
        GpuWorld moved = world with
        {
            MovedVersion = 2,
            MovedMin = new Vector3(99),
            MovedMax = new Vector3(100),
        };

        Render(run, renderer, moved, [CreateSpot()]);

        Assert.Single(GetMapDraws(run));
    }

    [Fact]
    public void ACaptureViewReadsTheMapsOfItsCamera()
    {
        using RenderTestRun run = new();
        Renderer renderer = Create(run);
        GpuWorld world = CreateWorld(run);
        RenderFrame frame = run.BeginFrame();
        Record(run, renderer, frame, world, [CreateSpot()]);
        RenderFrame capture = frame.ForView(1);
        Record(run, renderer, capture, world, [CreateSpot()], captureOf: 0);

        run.Present();

        Assert.Single(GetMapDraws(run));
    }

    [Fact]
    public void ACaptureViewHasNoShadowWhenItsCameraDidNotDrawTheMaps()
    {
        using RenderTestRun run = new();
        Renderer renderer = Create(run);
        GpuWorld world = CreateWorld(run);
        Render(run, renderer, world, [CreateSpot()]);
        RenderFrame capture = run.BeginFrame(view: 1);

        DrawnShadowMaps? maps = Record(run, renderer, capture, world, [CreateSpot()], captureOf: 0).Maps;

        Assert.Null(maps);
    }

    [Fact]
    public void ALightWithNoMapHasNoTextureInItsRow()
    {
        using RenderTestRun run = new();

        Render(run, Create(run), CreateWorld(run), [CreatePoint() with { Flags = 0 }, CreateSpot()]);

        GpuTexture[] first = GetFaces(run);
        Assert.Equal(GpuTexture.None, first[0]);
    }

    [Fact]
    public void TheShadowsOfTheSurfacesReadTheLightsThatCastThem()
    {
        using RenderTestRun run = new();
        GpuLight[] lights = [CreatePoint() with { Flags = 0 }, CreatePoint(), CreateSpot()];

        RenderShadows(run, Create(run), lights, new DrawnShadowMaps(run.CreateBuffer("Maps")));

        WriteSurfaceShadowsConstants constants = GetShadowConstants(run);
        Assert.Equal([1u, 2u], run.Api.GetRows<uint>(constants.ShadowedLights.Id)[..(int)constants.ShadowedCount]);
    }

    [Fact]
    public void TheShadowsOfTheSurfacesCountThePointLightsApart()
    {
        using RenderTestRun run = new();
        GpuLight[] lights = [CreatePoint(), CreatePoint(), CreateSpot()];

        RenderShadows(run, Create(run), lights, new DrawnShadowMaps(run.CreateBuffer("Maps")));

        WriteSurfaceShadowsConstants constants = GetShadowConstants(run);
        Assert.Equal((2u, 3u), (constants.ShadowedPoints, constants.ShadowedCount));
    }

    [Fact]
    public void AViewWithNoMapsWritesNoShadow()
    {
        using RenderTestRun run = new();

        RenderShadows(run, Create(run), [CreateSpot()], null);

        Assert.Empty(run.Api.Passes.GetNames());
    }

    [Fact]
    public void LightsThatCastNoShadowWriteNone()
    {
        using RenderTestRun run = new();
        GpuLight[] lights = [CreateSpot() with { Flags = 0 }];

        RenderShadows(run, Create(run), lights, new DrawnShadowMaps(run.CreateBuffer("Maps")));

        Assert.Empty(run.Api.Passes.GetNames());
    }

    private static Renderer Create(
        RenderTestRun run,
        ShadowMapsSettings? settings = null,
        LightShadowSettings? limits = null
    ) => new(settings ?? new ShadowMapsSettings(), limits ?? new LightShadowSettings(), run.Assets);

    private static GpuWorld CreateWorld(RenderTestRun run) =>
        run.CreateWorld(RenderTestRun.CreateBatch(BatchPhase.Opaque));

    // A light at the origin that reaches 10 meters.
    private static GpuLight CreatePoint() => new() { Range = 10, Flags = ShadowsBit };

    private static GpuLight CreateSpot() =>
        CreatePoint() with
        {
            LightCustomData = Vector4.UnitX,
            SpotLightTanAngle = 1,
        };

    // Records and presents a frame of the camera, whose passes the GPU keeps.
    private static CasterViews? Render(
        RenderTestRun run,
        Renderer renderer,
        in GpuWorld world,
        GpuLight[] lights,
        CasterViews? casters = null
    )
    {
        CasterViews? views = Record(run, renderer, run.BeginFrame(), world, lights, casters).Views;
        run.Present();

        return views;
    }

    private static (CasterViews? Views, DrawnShadowMaps? Maps) Record(
        RenderTestRun run,
        Renderer renderer,
        in RenderFrame frame,
        in GpuWorld world,
        GpuLight[] lights,
        CasterViews? casters = null,
        int? captureOf = null
    )
    {
        RenderView view = run.CreateView(new(64, 32)) with { CaptureOf = captureOf };
        WorldLights worldLights = new(run.CreateBuffer("Lights"), lights);
        CasterViews? views = renderer.RenderCasterViews(
            frame,
            run.Graph,
            new ShadowViewInputs(view, world, worldLights, casters, null)
        );
        DrawnShadowMaps? maps = renderer.RenderShadowMaps(
            frame,
            run.Graph,
            new ShadowDrawInputs(view, world, worldLights, views ?? default, run.CreateDraws(world))
        );

        return (views, maps);
    }

    private static void RenderShadows(RenderTestRun run, Renderer renderer, GpuLight[] lights, DrawnShadowMaps? maps)
    {
        renderer.RenderShadows(
            run.BeginFrame(),
            run.Graph,
            new ShadowSurfaceInputs(
                run.CreateGBuffer(run.CreateView(new(64, 32))),
                new WorldLights(run.CreateBuffer("Lights"), lights),
                maps
            )
        );
        run.Present();
    }

    private static IEnumerable<GpuPass> GetMapDraws(RenderTestRun run) =>
        run.Api.Passes.Where(static pass => pass.Name == "Draw shadow map");

    // The maps of the first light, as the shading reads them.
    private static GpuTexture[] GetFaces(RenderTestRun run) =>
        run.Api.GetRows<GpuTexture>(run.Api.GetBuffer(ShadowMapsResources.ShadowLights.Name).Id);

    private static WriteSurfaceShadowsConstants GetShadowConstants(RenderTestRun run) =>
        run.Api.GetConstants<WriteSurfaceShadowsConstants>(
            Assert.Single(run.Api.Passes, static pass => pass.Name == "Write surface shadows")
        );
}
