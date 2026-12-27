using System.Linq;
using System.Numerics;
using Magic.DeferredRendering;
using Magic.DeferredRendering.Culling;
using Magic.Graphics.Api;
using Magic.Graphics.Steps;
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
        using StepRun run = new();

        CasterViews? views = Render(run, Create(run), CreateWorld(run), [CreatePoint()]);

        Assert.Equal(6, views?.ClipFromWorld.Length);
    }

    [Fact]
    public void ASpotLightHasOneView()
    {
        using StepRun run = new();

        CasterViews? views = Render(run, Create(run), CreateWorld(run), [CreateSpot()]);

        Assert.Equal(1, views?.ClipFromWorld.Length);
    }

    [Fact]
    public void ALightThatCastsNoShadowHasNoView()
    {
        using StepRun run = new();

        CasterViews? views = Render(run, Create(run), CreateWorld(run), [CreateSpot() with { Flags = 0 }]);

        Assert.Equal(0, views?.ClipFromWorld.Length);
    }

    [Fact]
    public void AWorldWithNoCasterHasNoView()
    {
        using StepRun run = new();
        GpuWorld world = run.CreateWorld(StepRun.CreateBatch(BatchPhase.Opaque) with { CastsShadows = false });

        CasterViews? views = Render(run, Create(run), world, [CreateSpot()]);

        Assert.Equal(0, views?.ClipFromWorld.Length);
    }

    [Fact]
    public void OnlyTheFirstLightsOfEachKindHaveAMap()
    {
        using StepRun run = new();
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
        using StepRun run = new();
        Matrix4x4 taken = Matrix4x4.CreateScale(3);
        CasterViews casters = new(new[] { taken }, new GpuFrustum[1], new float[] { 7 });

        CasterViews? views = Render(run, Create(run), CreateWorld(run), [CreateSpot()], casters);

        Assert.Equal((taken, 7f), (views?.ClipFromWorld.Span[0], views?.TexelSizes.Span[0]));
    }

    [Fact]
    public void AMapDrawsTheListOfItsViewAfterThoseOfTheOtherCasters()
    {
        using StepRun run = new();
        CasterViews casters = new(new Matrix4x4[3], new GpuFrustum[3], new float[3]);

        Render(run, Create(run), CreateWorld(run), [CreateSpot()], casters);

        // The world has one draw, whose arguments are 20 bytes in each list. The lists of the casters begin at 2.
        GpuPass draw = Assert.Single(GetMapDraws(run));
        Assert.Equal((2ul + 3) * 20, draw.LastCommand.Offset);
    }

    [Fact]
    public void EachKindOfLightHasTheMapSizeOfItsSetting()
    {
        using StepRun run = new();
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
        using StepRun run = new();
        Renderer renderer = Create(run);
        GpuWorld world = CreateWorld(run);
        Render(run, renderer, world, [CreateSpot()]);

        Render(run, renderer, world, [CreateSpot()]);

        Assert.Empty(GetMapDraws(run));
    }

    [Fact]
    public void AMapThatIsNotDrawnAgainStillShadowsItsLight()
    {
        using StepRun run = new();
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
        using StepRun run = new();
        Renderer renderer = Create(run);
        GpuWorld world = CreateWorld(run);
        Render(run, renderer, world, [CreateSpot()]);

        Render(run, renderer, world, [CreateSpot() with { PositionRadius = Vector4.UnitX }]);

        Assert.Single(GetMapDraws(run));
    }

    [Fact]
    public void AMapDrawsAgainWhenTheInstancesWereMadeAgain()
    {
        using StepRun run = new();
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
        using StepRun run = new();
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
        using StepRun run = new();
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
        using StepRun run = new();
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
        using StepRun run = new();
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
        using StepRun run = new();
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
        using StepRun run = new();

        Render(run, Create(run), CreateWorld(run), [CreatePoint() with { Flags = 0 }, CreateSpot()]);

        GpuTexture[] first = GetFaces(run);
        Assert.Equal(GpuTexture.None, first[0]);
    }

    [Fact]
    public void TheShadowsOfTheSurfacesReadTheLightsThatCastThem()
    {
        using StepRun run = new();
        GpuLight[] lights = [CreatePoint() with { Flags = 0 }, CreatePoint(), CreateSpot()];

        RenderShadows(run, Create(run), lights, new DrawnShadowMaps(run.CreateBuffer("Maps")));

        WriteSurfaceShadowsConstants constants = GetShadowConstants(run);
        Assert.Equal([1u, 2u], run.Api.GetRows<uint>(constants.ShadowedLights.Id)[..(int)constants.ShadowedCount]);
    }

    [Fact]
    public void TheShadowsOfTheSurfacesCountThePointLightsApart()
    {
        using StepRun run = new();
        GpuLight[] lights = [CreatePoint(), CreatePoint(), CreateSpot()];

        RenderShadows(run, Create(run), lights, new DrawnShadowMaps(run.CreateBuffer("Maps")));

        WriteSurfaceShadowsConstants constants = GetShadowConstants(run);
        Assert.Equal((2u, 3u), (constants.ShadowedPoints, constants.ShadowedCount));
    }

    [Fact]
    public void AViewWithNoMapsWritesNoShadow()
    {
        using StepRun run = new();

        RenderShadows(run, Create(run), [CreateSpot()], null);

        Assert.Empty(run.Api.Passes.GetNames());
    }

    [Fact]
    public void LightsThatCastNoShadowWriteNone()
    {
        using StepRun run = new();
        GpuLight[] lights = [CreateSpot() with { Flags = 0 }];

        RenderShadows(run, Create(run), lights, new DrawnShadowMaps(run.CreateBuffer("Maps")));

        Assert.Empty(run.Api.Passes.GetNames());
    }

    private static Renderer Create(
        StepRun run,
        ShadowMapsSettings? settings = null,
        LightShadowSettings? limits = null
    ) => new(settings ?? new ShadowMapsSettings(), limits ?? new LightShadowSettings(), run.Assets);

    private static GpuWorld CreateWorld(StepRun run) => run.CreateWorld(StepRun.CreateBatch(BatchPhase.Opaque));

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
        StepRun run,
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
        StepRun run,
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

    private static void RenderShadows(StepRun run, Renderer renderer, GpuLight[] lights, DrawnShadowMaps? maps)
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

    private static IEnumerable<GpuPass> GetMapDraws(StepRun run) =>
        run.Api.Passes.Where(static pass => pass.Name == "Draw shadow map");

    // The maps of the first light, as the shading reads them.
    private static GpuTexture[] GetFaces(StepRun run) =>
        run.Api.GetRows<GpuTexture>(run.Api.GetBuffer(ShadowMapsResources.ShadowLights.Name).Id);

    private static WriteSurfaceShadowsConstants GetShadowConstants(StepRun run) =>
        run.Api.GetConstants<WriteSurfaceShadowsConstants>(
            Assert.Single(run.Api.Passes, static pass => pass.Name == "Write surface shadows")
        );
}
