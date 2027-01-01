using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using Magic.Graphics.Api;
using Magic.Graphics.Features;
using Magic.Graphics.Output;
using Magic.Graphics.Worlds;
using Magic.Resources.Components;
using Magic.Testing;
using Xunit;

namespace Magic.DeferredRendering.Tests;

/// <summary>
/// The surfaces and the light of a view: the prepass of what occludes, the light over it, and the transparent layers
/// over that.
/// </summary>
public sealed class RendererTests
{
    [Fact]
    public void OnlyTheFirstDrawOfThePrepassClearsTheSurfaces()
    {
        using RenderTestRun run = new();
        GpuWorld world = run.CreateWorld(RenderTestRun.CreateBatch(BatchPhase.Opaque, "Wood"));

        RenderSurfaces(run, Create(run), world);

        // The batch draws from the early list and from the late list.
        Assert.Equal(
            [TargetLoad.Clear, TargetLoad.Keep],
            run.Present().Where(IsPrepass).Select(static pass => pass.Targets.Colors[0].Load)
        );
    }

    [Fact]
    public void AViewWithNoBatchClearsTheSurfaces()
    {
        using RenderTestRun run = new();

        RenderSurfaces(run, Create(run), run.CreateWorld());

        GpuPass clear = Assert.Single(run.Present(), static pass => pass.Kind == GpuPassKind.Draw);
        Assert.Equal(TargetLoad.Clear, clear.Targets.Depth?.Load);
    }

    [Fact]
    public void ABatchWhoseShaderFailedLeavesTheOtherBatchesDrawn()
    {
        using RenderTestRun run = new();
        run.Api.ShaderStates["DrawMaskedPrepassPixel"] = GpuState.Failed;
        GpuWorld world = run.CreateWorld(
            RenderTestRun.CreateBatch(BatchPhase.Masked, "Leaves"),
            RenderTestRun.CreateBatch(BatchPhase.Opaque, "Wood")
        );

        RenderSurfaces(run, Create(run), world);

        Assert.Equal(["Draw prepass Wood", "Draw prepass Wood"], run.Present().Where(IsPrepass).GetNames());
    }

    [Fact]
    public void ABatchWhoseShaderFailedFailsTheFrame()
    {
        using RenderTestRun run = new();
        run.Api.ShaderStates["DrawPrepassPixel"] = GpuState.Failed;
        GpuWorld world = run.CreateWorld(RenderTestRun.CreateBatch(BatchPhase.Opaque));

        RenderFrame frame = RenderSurfaces(run, Create(run), world);

        Assert.Equal([(RenderFailureKind.Shader, "A material was not drawn")], frame.Failures);
    }

    [Fact]
    public void ABatchWhoseShaderBuildsIsNotDrawn()
    {
        using RenderTestRun run = new();
        run.Api.ShaderStates["DrawPrepassPixel"] = GpuState.Loading;
        GpuWorld world = run.CreateWorld(RenderTestRun.CreateBatch(BatchPhase.Opaque));

        RenderSurfaces(run, Create(run), world);

        Assert.DoesNotContain(run.Present(), IsPrepass);
    }

    [Fact]
    public void ATwoSidedMaterialDrawsBothSides()
    {
        using RenderTestRun run = new();
        GpuWorld world = run.CreateWorld(RenderTestRun.CreateBatch(BatchPhase.Opaque) with { IsDoubleSided = true });

        RenderSurfaces(run, Create(run), world);

        Assert.All(run.Present().Where(IsPrepass), static pass => Assert.Equal(CullMode.None, pass.DrawShaders?.Cull));
    }

    [Fact]
    public void AMaterialThatIsNotTransparentMakesNoLayers()
    {
        using RenderTestRun run = new();
        GpuWorld world = run.CreateWorld(RenderTestRun.CreateBatch(BatchPhase.Opaque));
        Renderer renderer = Create(run);

        GBuffer? gbuffer = renderer.RenderSurfaces(run.BeginFrame(), run.Graph, CreateInput(run, world));

        Assert.True(gbuffer?.Layers.IsNone);
    }

    [Theory]
    [InlineData(BatchPhase.Transmissive)]
    [InlineData(BatchPhase.Transparent)]
    public void ATransparentMaterialIsResolvedToLayersAfterItsDraws(BatchPhase phase)
    {
        using RenderTestRun run = new();
        GpuWorld world = run.CreateWorld(RenderTestRun.CreateBatch(phase));

        RenderSurfaces(run, Create(run), world);

        Assert.Equal(["Draw transparency", "Resolve layers"], run.Present().GetNames()[^2..]);
    }

    [Fact]
    public void ATransparentMaterialKeepsTheDepthOfWhatOccludes()
    {
        using RenderTestRun run = new();
        GpuWorld world = run.CreateWorld(RenderTestRun.CreateBatch(BatchPhase.Transparent));

        RenderSurfaces(run, Create(run), world);

        GpuPass draw = Assert.Single(run.Present(), static pass => pass.Name == "Draw transparency");
        Assert.Equal((TargetLoad.Keep, DepthMode.Test), (draw.Targets.Depth?.Load, draw.DrawShaders?.Depth));
    }

    [Fact]
    public void TheHeadsOfTheTransparencyAreClearedWhenTheyAreNew()
    {
        using RenderTestRun run = new();
        GpuWorld world = run.CreateWorld(RenderTestRun.CreateBatch(BatchPhase.Transparent));
        Renderer renderer = Create(run);
        RenderSurfaces(run, renderer, world);
        int first = CountClears(run.Present());
        RenderSurfaces(run, renderer, world);

        int second = CountClears(run.Present());

        // The counters and the counts of the tiles are cleared in each frame.
        Assert.Equal((3, 2), (first, second));
    }

    [Fact]
    public void ATransparencyListThatDroppedFragmentsWarns()
    {
        using RenderTestRun run = new();
        run.Api.ReadBackBytes = MemoryMarshal.AsBytes<uint>([0, 7, 5]).ToArray();
        GpuWorld world = run.CreateWorld(RenderTestRun.CreateBatch(BatchPhase.Transparent));
        SurfaceDrawInputs input = CreateInput(run, world);
        // The counts are read in one frame of 60.
        input = input with
        {
            View = input.View with { FrameIndex = 60 },
        };

        Create(run).RenderSurfaces(run.BeginFrame(), run.Graph, input);

        Assert.Contains(run.Lines, static line => line.Contains("dropped 7 fragments", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(TargetLoad.Keep)]
    [InlineData(TargetLoad.Clear)]
    public void TheTargetsOfASurfacePassAllHaveItsLoad(TargetLoad load)
    {
        using RenderTestRun run = new();
        GBuffer gbuffer = CreateGBuffer(run, Create(run), run.CreateWorld());

        GpuRenderTargets targets = gbuffer.GetTargets(load);

        Assert.Equal(
            Enumerable.Repeat<TargetLoad?>(load, 6),
            targets.Colors.Select(static target => (TargetLoad?)target.Load).Append(targets.Depth?.Load)
        );
    }

    [Fact]
    public void ASurfacePassCannotDiscardTheSurfaces()
    {
        using RenderTestRun run = new();
        GBuffer gbuffer = CreateGBuffer(run, Create(run), run.CreateWorld());

        Assert.Throws<ArgumentOutOfRangeException>(() => gbuffer.GetTargets(TargetLoad.Discard));
    }

    [Fact]
    public void ThePictureOfAViewIsWhatTheLightDrew()
    {
        using RenderTestRun run = new();
        Renderer renderer = Create(run);
        GpuWorld world = run.CreateWorld();
        GBuffer gbuffer = CreateGBuffer(run, renderer, world);

        Picture? picture = RenderLight(run, renderer, world, gbuffer);

        Assert.Equal(new Picture(gbuffer.Final, new(64, 32)), picture);
    }

    [Fact]
    public void TheLightClearsThePicture()
    {
        using RenderTestRun run = new();
        Renderer renderer = Create(run);
        GpuWorld world = run.CreateWorld();
        GBuffer gbuffer = CreateGBuffer(run, renderer, world);

        RenderLight(run, renderer, world, gbuffer);

        GpuTarget target = Assert.Single(run.GetPass("Light surfaces").Targets.Colors);
        Assert.Equal((gbuffer.Final, TargetLoad.Clear), (target.Texture, target.Load));
    }

    [Fact]
    public void ADebugViewOfDataIsShownAsItIs()
    {
        using RenderTestRun run = new();
        Renderer renderer = Create(run);
        GpuWorld world = run.CreateWorld();
        GBuffer gbuffer = CreateGBuffer(run, renderer, world);
        DebugView normal = DeferredDebugViews.Views.Single(static view => view.Name == "Normal");

        Picture? picture = RenderLight(run, renderer, world, gbuffer, normal);

        Assert.Equal((gbuffer.Final, OutputMode.RawValue), (picture?.Display, picture?.Mode));
    }

    [Fact]
    public void ADebugViewOfLightGoesThroughThePostEffects()
    {
        using RenderTestRun run = new();
        Renderer renderer = Create(run);
        GpuWorld world = run.CreateWorld();
        GBuffer gbuffer = CreateGBuffer(run, renderer, world);
        DebugView light = DeferredDebugViews.Views.Single(static view => view.Name == "LightingOnly");

        Picture? picture = RenderLight(run, renderer, world, gbuffer, light);

        Assert.Null(picture?.Display);
    }

    [Fact]
    public void TheMotionViewShowsTheMotionOfThePrepass()
    {
        using RenderTestRun run = new();
        Renderer renderer = Create(run);
        GpuWorld world = run.CreateWorld();
        GBuffer gbuffer = CreateGBuffer(run, renderer, world);

        Picture? picture = RenderLight(run, renderer, world, gbuffer, DeferredDebugViews.Motion);

        Assert.Equal((gbuffer.Motion, OutputMode.Motion), (picture?.Display, picture?.Mode));
    }

    [Fact]
    public void TheShaderGetsTheNumberOfTheDebugView()
    {
        using RenderTestRun run = new();
        Renderer renderer = Create(run);
        GpuWorld world = run.CreateWorld();
        GBuffer gbuffer = CreateGBuffer(run, renderer, world);
        DebugView roughness = DeferredDebugViews.Views.Single(static view => view.Name == "Roughness");

        RenderLight(run, renderer, world, gbuffer, roughness);

        ShadingConstants constants = run.Api.GetConstants<ShadingConstants>(run.GetPass("Light surfaces"));
        Assert.Equal(SurfaceDebugView.Roughness, constants.DebugView);
    }

    [Fact]
    public void TheFarLayerIsLitBeforeTheNearLayer()
    {
        using RenderTestRun run = new();
        Renderer renderer = Create(run);
        GpuWorld world = run.CreateWorld(RenderTestRun.CreateBatch(BatchPhase.Transparent));
        GBuffer gbuffer = CreateGBuffer(run, renderer, world);

        RenderLight(run, renderer, world, gbuffer);

        Assert.Equal(
            ["Light surfaces", "Light layer 2", "Copy far tiles", "Light layer 1"],
            run.Api.Passes.GetNames().Where(static name => name != "Measure room light")
        );
    }

    [Fact]
    public void TheLayersAreNotLitWhileTheLightBuilds()
    {
        using RenderTestRun run = new();
        Renderer renderer = Create(run);
        GpuWorld world = run.CreateWorld(RenderTestRun.CreateBatch(BatchPhase.Transparent));
        GBuffer gbuffer = CreateGBuffer(run, renderer, world);
        run.Api.ShaderStates["DrawDeferredLightingPixel"] = GpuState.Loading;

        RenderLight(run, renderer, world, gbuffer);

        Assert.DoesNotContain("Light layer 1", run.Api.Passes.GetNames());
    }

    [Fact]
    public void TheShadingGetsTheRoomLightOfTheFrameBefore()
    {
        using RenderTestRun run = new();
        Renderer renderer = Create(run);
        GpuWorld world = run.CreateWorld();
        RenderLight(run, renderer, world, CreateGBuffer(run, renderer, world));
        GpuUse measured = Assert.Single(
            run.GetPass("Measure room light").Uses.ToArray(),
            static use => use.Access == GpuAccess.ShaderWrite
        );

        RenderLight(run, renderer, world, CreateGBuffer(run, renderer, world));

        ShadingConstants constants = run.Api.GetConstants<ShadingConstants>(run.GetPass("Light surfaces"));
        Assert.Equal(measured.Id, constants.RoomLight.Id);
    }

    [Fact]
    public void TheFirstFrameHasNoRoomLight()
    {
        using RenderTestRun run = new();
        Renderer renderer = Create(run);
        GpuWorld world = run.CreateWorld();
        GBuffer gbuffer = CreateGBuffer(run, renderer, world);

        RenderLight(run, renderer, world, gbuffer);

        ShadingConstants constants = run.Api.GetConstants<ShadingConstants>(run.GetPass("Light surfaces"));
        Assert.True(constants.RoomLight.IsNone);
    }

    [Fact]
    public void TheSunIsTheDirectionalLight()
    {
        using RenderTestRun run = new();
        Renderer renderer = Create(run);
        GpuWorld world = run.CreateWorld() with
        {
            Sun = new Sun(Vector3.UnitY, new Vector3(1, 2, 3), 0.01f, DirectionalLightMode.Sun),
        };
        GBuffer gbuffer = CreateGBuffer(run, renderer, world);

        RenderLight(run, renderer, world, gbuffer);

        GpuLights lights = GetLights(run);
        Assert.Equal((1u, new Vector4(1, 2, 3, 1)), (lights.DirectionalLightCount, lights.DirectionalLight.Color));
    }

    [Fact]
    public void AWorldWithNoSunHasNoDirectionalLight()
    {
        using RenderTestRun run = new();
        Renderer renderer = Create(run);
        GpuWorld world = run.CreateWorld();
        GBuffer gbuffer = CreateGBuffer(run, renderer, world);

        RenderLight(run, renderer, world, gbuffer);

        Assert.Equal(0u, GetLights(run).DirectionalLightCount);
    }

    private static bool IsPrepass(GpuPass pass) => pass.Name.Contains("prepass", StringComparison.Ordinal);

    private static int CountClears(IEnumerable<GpuPass> passes) =>
        passes
            .SelectMany(static pass => pass.Commands.ToArray())
            .Count(static command => command.Kind == GpuCommandKind.FillBuffer);

    private static Renderer Create(RenderTestRun run) => new(new LightShadowSettings(), run.Assets, run.Log);

    private static SurfaceDrawInputs CreateInput(RenderTestRun run, in GpuWorld world) =>
        new(run.CreateView(new(64, 32)), world, run.CreateDraws(world));

    private static RenderFrame RenderSurfaces(RenderTestRun run, Renderer renderer, in GpuWorld world)
    {
        RenderFrame frame = run.BeginFrame();
        renderer.RenderSurfaces(frame, run.Graph, CreateInput(run, world));

        return frame;
    }

    // The surfaces of a frame of their own, for the light of the next frame.
    private static GBuffer CreateGBuffer(RenderTestRun run, Renderer renderer, in GpuWorld world)
    {
        GBuffer? gbuffer = renderer.RenderSurfaces(run.BeginFrame(), run.Graph, CreateInput(run, world));
        run.Present();

        return gbuffer ?? throw new InvalidOperationException("The surfaces were not drawn.");
    }

    private static Picture? RenderLight(
        RenderTestRun run,
        Renderer renderer,
        in GpuWorld world,
        in GBuffer gbuffer,
        DebugView? debugView = null
    )
    {
        Picture? picture = renderer.RenderLight(
            run.BeginFrame(debugView: debugView),
            run.Graph,
            new LightInputs(
                gbuffer,
                world,
                new WorldLights(run.CreateBuffer("Lights"), default),
                run.CreateDraws(world),
                null,
                null
            )
        );
        run.Present();

        return picture;
    }

    private static GpuLights GetLights(RenderTestRun run)
    {
        ShadingConstants constants = run.Api.GetConstants<ShadingConstants>(run.GetPass("Light surfaces"));

        return run.Api.GetRows<GpuLights>(constants.Lights.Id)[0];
    }
}
