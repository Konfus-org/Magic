using System.Linq;
using System.Numerics;
using Magic.DeferredRendering.Culling;
using Magic.Graphics.Api;
using Magic.Graphics.Features;
using Magic.Graphics.Output;
using Magic.Graphics.Views;
using Magic.Graphics.Worlds;
using Magic.Resources.Components;
using Magic.Testing;
using Xunit;

namespace Magic.CascadedShadows.Tests;

/// <summary>
/// The shadows of the sun: four cascades that the GPU fits to the picture, a map for each of them, and the light that
/// the maps leave at each pixel.
/// </summary>
/// <remarks>
/// The view of the camera keeps the maps of the two far cascades from frame to frame. A capture view keeps none.
/// </remarks>
public sealed class RendererTests
{
    [Fact]
    public void AWorldWithNoSunHasNoCascade()
    {
        using RenderTestRun run = new();
        GpuWorld world = CreateWorld(run) with { Sun = null };

        RenderCascades(run, Create(run), world);

        Assert.Empty(run.Api.Passes.GetNames());
    }

    [Fact]
    public void AWorldWithNoCasterHasNoCascade()
    {
        using RenderTestRun run = new();
        GpuWorld world = run.CreateWorld(
            RenderTestRun.CreateBatch(BatchPhase.Opaque) with
            {
                CastsShadows = false,
            }
        ) with
        {
            Sun = CreateSun(Vector3.UnitY),
        };

        RenderCascades(run, Create(run), world);

        Assert.Empty(run.Api.Passes.GetNames());
    }

    [Theory]
    [InlineData(null, 2)]
    [InlineData(0, 4)]
    public void OnlyTheCascadesWithNoKeptMapGetAReceiverMask(int? captureOf, int masked)
    {
        using RenderTestRun run = new();
        RenderView view = run.CreateView(new(64, 32)) with { CaptureOf = captureOf };

        CasterViews? views = Create(run)
            .RenderCascadeViews(run.BeginFrame(), run.Graph, new CascadeViewInputs(view, CreateWorld(run), null));

        Assert.Equal((4, masked), (views?.GpuViewCount, views?.MaskedViewCount));
    }

    [Fact]
    public void TheMapsOfTheCameraGrowWithTheSettingAndTheKeptOnesHaveAMargin()
    {
        using RenderTestRun run = new();
        Renderer renderer = Create(run, new CascadedShadowsSettings { DirectionalMapSize = 100 });

        RenderCascades(run, renderer, CreateWorld(run));

        Assert.Equal([200, 100, 640, 640], GetMapSizes(run));
    }

    [Fact]
    public void TheMapsOfACaptureViewAreSmaller()
    {
        using RenderTestRun run = new();
        Renderer renderer = Create(run, new CascadedShadowsSettings { DirectionalMapSize = 100 });

        RenderCascades(run, renderer, CreateWorld(run), captureOf: 0);

        Assert.Equal([100, 100, 512, 512], GetMapSizes(run));
    }

    [Fact]
    public void OnlyTheFirstCascadesClearTheirMaps()
    {
        using RenderTestRun run = new();

        RenderCascades(run, Create(run), CreateWorld(run));

        Assert.Equal(
            [TargetLoad.Clear, TargetLoad.Clear, TargetLoad.Keep, TargetLoad.Keep],
            GetMapDraws(run).Select(static pass => pass.Targets.Depth?.Load)
        );
    }

    [Fact]
    public void ACaptureViewKeepsNoMap()
    {
        using RenderTestRun run = new();

        RenderCascades(run, Create(run), CreateWorld(run), captureOf: 0);

        Assert.DoesNotContain("Keep sun maps", run.Api.Passes.GetNames());
    }

    [Fact]
    public void ANewKeptMapIsStale()
    {
        using RenderTestRun run = new();

        RenderCascades(run, Create(run), CreateWorld(run));

        Assert.Equal(0b11u, GetSetup(run).StaleKeptMaps);
    }

    [Fact]
    public void AKeptMapThatWasDrawnIsNotStale()
    {
        using RenderTestRun run = new();
        Renderer renderer = Create(run);
        GpuWorld world = CreateWorld(run);
        RenderCascades(run, renderer, world);

        RenderCascades(run, renderer, world);

        Assert.Equal(0u, GetSetup(run).StaleKeptMaps);
    }

    // The setup draws each kept map again in its turn, by the count of the frame, so a map shows a changed model,
    // material or texture with no other sign.
    [Fact]
    public void TheTurnOfAKeptMapGoesOnInEachFrame()
    {
        using RenderTestRun run = new();
        Renderer renderer = Create(run);
        GpuWorld world = CreateWorld(run);
        RenderCascades(run, renderer, world);
        uint before = GetSetup(run).FrameCount;

        RenderCascades(run, renderer, world);

        Assert.Equal(before + 1, GetSetup(run).FrameCount);
    }

    [Fact]
    public void AKeptMapIsStaleAfterAFlush()
    {
        using RenderTestRun run = new();
        Renderer renderer = Create(run);
        GpuWorld world = CreateWorld(run);
        RenderCascades(run, renderer, world);
        run.Flush();

        RenderCascades(run, renderer, world);

        Assert.Equal(0b11u, GetSetup(run).StaleKeptMaps);
    }

    [Fact]
    public void AKeptMapWhoseDrawTheGpuLeftOutIsStale()
    {
        using RenderTestRun run = new();
        Renderer renderer = Create(run);
        GpuWorld world = CreateWorld(run);
        run.Api.LeftOut.Add("Draw shadow map");
        RenderCascades(run, renderer, world);

        RenderCascades(run, renderer, world);

        Assert.Equal(0b11u, GetSetup(run).StaleKeptMaps);
    }

    [Fact]
    public void TheCascadesReachAsFarAsTheSettingSays()
    {
        using RenderTestRun run = new();
        CascadedShadowsSettings settings = new();
        Renderer renderer = Create(run, settings);
        settings.MaxDistance = 50;

        RenderCascades(run, renderer, CreateWorld(run));

        Assert.Equal(50, GetSetup(run).MaxDistance);
    }

    [Fact]
    public void TheSunCastsNoShadowWhileAShaderOfTheFitBuilds()
    {
        using RenderTestRun run = new();
        run.Api.ShaderStates["TightenCascades"] = GpuState.Loading;

        DrawnCascades? drawn = RenderCascades(run, Create(run), CreateWorld(run));

        Assert.Null(drawn);
    }

    [Fact]
    public void AViewThatLosesTheSunDrawsNoCascadeOfTheFrameBefore()
    {
        using RenderTestRun run = new();
        Renderer renderer = Create(run);
        GpuWorld world = CreateWorld(run);
        RenderCascades(run, renderer, world);

        DrawnCascades? drawn = RenderCascades(run, renderer, world with { Sun = null });

        Assert.Null(drawn);
    }

    [Fact]
    public void AViewWithNoMapsHasNoShadow()
    {
        using RenderTestRun run = new();

        RenderSunShadows(run, Create(run), hasMaps: false);

        Assert.Empty(run.Api.Passes.GetNames());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheSettingTurnsTheScreenSpaceShadowsOnAndOff(bool isOn)
    {
        using RenderTestRun run = new();
        Renderer renderer = Create(run, new CascadedShadowsSettings { ScreenSpace = isOn });

        RenderSunShadows(run, renderer);

        Assert.Equal(isOn, run.Api.Passes.GetNames().Contains("Write screen-space shadow"));
    }

    [Fact]
    public void AScreenSpaceShadowThatFailedLeavesTheShadowOfTheMaps()
    {
        using RenderTestRun run = new();
        run.Api.ShaderStates["WriteScreenSpaceShadow"] = GpuState.Failed;

        RenderSunShadows(run, Create(run));

        Assert.Equal(["Write sun shadows"], run.Api.Passes.GetNames());
    }

    [Fact]
    public void TheShadowReadsTheScreenSpaceShadow()
    {
        using RenderTestRun run = new();

        RenderSunShadows(run, Create(run));

        GpuPass shadow = run.GetPass("Write sun shadows");
        WriteSunShadowsConstants constants = run.Api.GetConstants<WriteSunShadowsConstants>(shadow);
        Assert.True(shadow.Reads(constants.ScreenSpaceShadow));
    }

    [Fact]
    public void TheCascadesViewDrawsOverThePicture()
    {
        using RenderTestRun run = new();

        RenderSunShadows(run, Create(run), debugView: Renderer.CascadesView);

        GpuTarget picture = Assert.Single(run.GetPass("Draw cascades").Targets.Colors);
        Assert.Equal("Final", run.Api.GetDescription(picture.Texture).Name);
    }

    [Theory]
    [InlineData(0, 0, 1)]
    [InlineData(0.4f, -0.2f, 1)]
    [InlineData(1, 0.3f, 0.1f)]
    [InlineData(0, 1, 0)]
    [InlineData(-0.5f, 0.2f, -1)]
    [InlineData(0, 0, -1)]
    public void TheWavesOfTheScreenSpaceShadowHaveAThreadForEachPixel(float x, float y, float z)
    {
        using RenderTestRun run = new();

        RenderSunShadows(run, Create(run), directionToLight: Vector3.Normalize(new Vector3(x, y, z)));

        long threads = run
            .Api.Passes.Where(static pass => pass.Name == "Write screen-space shadow")
            .Sum(static pass => 64L * 64 * pass.LastCommand.Y * pass.LastCommand.Z);
        Assert.InRange(threads, 640 * 384, 3 * 640 * 384);
    }

    [Theory]
    [InlineData(0, 0, 1, 320, 192, 1)]
    [InlineData(0.5f, 0, 1, 416, 192, 1)]
    [InlineData(0, 0.5f, 1, 320, 96, 1)]
    [InlineData(0, 0, -1, 320, 192, -1)]
    public void TheRaysOfTheScreenSpaceShadowGoToThePixelOfTheSun(
        float x,
        float y,
        float z,
        float pixelX,
        float pixelY,
        float side
    )
    {
        using RenderTestRun run = new();

        RenderSunShadows(run, Create(run), directionToLight: new Vector3(x, y, z));

        GpuPass wave = run.Api.Passes.First(static pass => pass.Name == "Write screen-space shadow");
        Vector4 light = run.Api.GetConstants<WriteScreenSpaceShadowConstants>(wave).LightCoordinate;
        Assert.Equal(0, (new Vector3(light.X, light.Y, light.W) - new Vector3(pixelX, pixelY, side)).Length(), 0.01f);
    }

    private static Renderer Create(RenderTestRun run, CascadedShadowsSettings? settings = null) =>
        new(settings ?? new CascadedShadowsSettings(), run.Assets);

    private static Sun CreateSun(Vector3 directionToLight) =>
        new(directionToLight, Vector3.One, 0.01f, DirectionalLightMode.Sun);

    // A world with one caster and the sun over it.
    private static GpuWorld CreateWorld(RenderTestRun run) =>
        run.CreateWorld(RenderTestRun.CreateBatch(BatchPhase.Opaque)) with
        {
            Sun = CreateSun(Vector3.UnitY),
        };

    // Fits and draws the cascades of a frame, whose passes the GPU keeps.
    private static DrawnCascades? RenderCascades(
        RenderTestRun run,
        Renderer renderer,
        in GpuWorld world,
        int? captureOf = null
    )
    {
        RenderFrame frame = run.BeginFrame();
        RenderView view = run.CreateView(new(64, 32)) with { CaptureOf = captureOf };
        renderer.RenderCascadeViews(frame, run.Graph, new CascadeViewInputs(view, world, null));
        DrawnCascades? drawn = renderer.RenderCascades(
            frame,
            run.Graph,
            new CascadeDrawInputs(world, run.CreateDraws(world))
        );
        run.Present();

        return drawn;
    }

    // Writes the shadow of the sun over a view of 640 x 384.
    private static void RenderSunShadows(
        RenderTestRun run,
        Renderer renderer,
        bool hasMaps = true,
        DebugView? debugView = null,
        Vector3? directionToLight = null
    )
    {
        GpuWorld world = run.CreateWorld() with { Sun = CreateSun(directionToLight ?? Vector3.UnitZ) };
        DrawnCascades? maps = hasMaps ? new DrawnCascades(run.CreateBuffer("Cascades")) : null;
        renderer.RenderSunShadows(
            run.BeginFrame(debugView: debugView),
            run.Graph,
            new SunShadowSurfaceInputs(run.CreateGBuffer(run.CreateView(new(640, 384))), world, maps)
        );
        run.Present();
    }

    private static IEnumerable<GpuPass> GetMapDraws(RenderTestRun run) =>
        run.Api.Passes.Where(static pass => pass.Name == "Draw shadow map");

    private static IEnumerable<int> GetMapSizes(RenderTestRun run) =>
        GetMapDraws(run).Select(pass => run.Api.GetDescription(pass.Targets.Depth?.Texture ?? default).Width);

    private static SetupCascadesConstants GetSetup(RenderTestRun run) =>
        run.Api.GetConstants<SetupCascadesConstants>(run.GetPass("Set up cascades"));
}
