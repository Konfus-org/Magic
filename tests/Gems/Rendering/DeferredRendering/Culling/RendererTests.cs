using System.Linq;
using System.Numerics;
using Magic.DeferredRendering.Culling;
using Magic.Graphics.Api;
using Magic.Graphics.Features;
using Magic.Graphics.Views;
using Magic.Graphics.Worlds;
using Magic.Testing;
using Xunit;
using CullingRenderer = Magic.DeferredRendering.Culling.Renderer;

namespace Magic.DeferredRendering.Tests.Culling;

/// <summary>
/// The culling of the instances of a view and of the views of the lights, which gives each of them a draw list.
/// </summary>
/// <remarks>
/// The early list is culled against the depth pyramid of the frame before, and the late list against the pyramid of
/// this frame.
/// </remarks>
public sealed class RendererTests
{
    [Fact]
    public void AViewHasNoDrawListsWhileAShaderBuilds()
    {
        using RenderTestRun run = new();
        run.Api.ShaderStates["ScatterInstances"] = GpuState.Loading;

        DrawLists? lists = Render(run, Create(run), CreateInputs(run));

        Assert.Null(lists);
    }

    [Fact]
    public void AShaderThatBuildsIsNoFailure()
    {
        using RenderTestRun run = new();
        run.Api.ShaderStates["ScatterInstances"] = GpuState.Loading;
        RenderFrame frame = run.BeginFrame();

        Create(run).RenderDrawLists(frame, run.Graph, CreateInputs(run));

        Assert.Equal([], frame.Failures);
    }

    [Fact]
    public void AWorldWithMoreInstancesThanASlotCanNameFailsTheFrame()
    {
        using RenderTestRun run = new();
        CullInputs inputs = CreateInputs(run);
        inputs = inputs with { World = inputs.World with { InstanceCount = 1 << 24 } };
        RenderFrame frame = run.BeginFrame();

        Create(run).RenderDrawLists(frame, run.Graph, inputs);

        Assert.Equal([(RenderFailureKind.Resource, "The world was not culled")], frame.Failures);
    }

    [Fact]
    public void ThePyramidHasThePowerOfTwoBelowEachSideOfTheView()
    {
        using RenderTestRun run = new();
        CullInputs inputs = CreateInputs(run) with { View = run.CreateView(new(100, 60)) };

        Render(run, Create(run), inputs);

        TextureDescription pyramid = run.Api.GetDescription(GetPyramid(run));
        Assert.Equal((64, 32, 7), (pyramid.Width, pyramid.Height, pyramid.LevelCount));
    }

    [Fact]
    public void TheFirstFrameCullsAgainstNoPyramid()
    {
        using RenderTestRun run = new();

        Render(run, Create(run), CreateInputs(run));

        Assert.Equal(0u, run.GetPass("Cull instances early").Constants.Y);
    }

    [Fact]
    public void AFrameCullsAgainstThePyramidOfTheFrameBefore()
    {
        using RenderTestRun run = new();
        CullingRenderer renderer = Create(run);
        CullInputs inputs = CreateInputs(run);
        Render(run, renderer, inputs);

        Render(run, renderer, inputs);

        Assert.Equal(GetPyramid(run).Id, run.GetPass("Cull instances early").Constants.Y);
    }

    [Fact]
    public void AFrameAfterAFlushCullsAgainstNoPyramid()
    {
        using RenderTestRun run = new();
        CullingRenderer renderer = Create(run);
        CullInputs inputs = CreateInputs(run);
        Render(run, renderer, inputs);
        run.Flush();

        Render(run, renderer, inputs);

        Assert.Equal(0u, run.GetPass("Cull instances early").Constants.Y);
    }

    [Fact]
    public void TheInstancesAreCulledInGroupsOf64()
    {
        using RenderTestRun run = new();
        CullInputs inputs = CreateInputs(run);
        inputs = inputs with { World = inputs.World with { InstanceCount = 129 } };

        Render(run, Create(run), inputs);

        Assert.Equal(3u, run.GetPass("Cull instances early").LastCommand.X);
    }

    [Fact]
    public void AFrameWithNoViewOfALightCullsNone()
    {
        using RenderTestRun run = new();

        Render(run, Create(run), CreateInputs(run));

        Assert.DoesNotContain("Cull light views", run.Api.Passes.GetNames());
    }

    [Fact]
    public void TheAuxiliaryListsComeAfterTheListsOfTheCasters()
    {
        using RenderTestRun run = new();
        CullInputs inputs = CreateInputs(run) with { Casters = CreateCasters([1, 2]), Auxiliary = CreateAuxiliary(3) };

        DrawLists? lists = Render(run, Create(run), inputs);

        Assert.Equal(DrawLists.FirstCasterList + 2, lists?.FirstAuxiliaryList);
    }

    [Fact]
    public void TheCullingGetsTheTexelsOfTheCastersThenOfTheAuxiliaryViews()
    {
        using RenderTestRun run = new();
        CullInputs inputs = CreateInputs(run) with { Casters = CreateCasters([1, 2]), Auxiliary = CreateAuxiliary(3) };

        Render(run, Create(run), inputs);

        CullConstants constants = run.Api.GetConstants<CullConstants>(run.GetPass("Cull light views"));
        Assert.Equal([1f, 2f, 3f], run.Api.GetRows<float>(constants.LightTexels.Id)[..3]);
    }

    [Fact]
    public void EachViewOfALightIsCulled()
    {
        using RenderTestRun run = new();
        CullInputs inputs = CreateInputs(run) with { Casters = CreateCasters([1, 2]), Auxiliary = CreateAuxiliary(3) };

        Render(run, Create(run), inputs);

        Assert.Equal(3u, run.GetPass("Cull light views").LastCommand.Y);
    }

    [Fact]
    public void ACasterThatIsNotMaskedMarksNoReceivers()
    {
        using RenderTestRun run = new();
        CullInputs inputs = CreateInputs(run) with { Casters = CreateCasters([1, 2]) };

        Render(run, Create(run), inputs);

        Assert.DoesNotContain("Mark receivers", run.Api.Passes.GetNames());
    }

    [Fact]
    public void TheReceiversAreMarkedBeforeTheLightViewsAreCulled()
    {
        using RenderTestRun run = new();
        CullInputs inputs = CreateInputs(run) with
        {
            Casters = CreateCasters([1, 2]) with { GpuViewCount = 2, MaskedViewCount = 2 },
        };

        Render(run, Create(run), inputs);

        Assert.Equal(
            ["Mark receivers", "Reduce receivers", "Cull light views"],
            run.Api.Passes.GetNames()
                .Where(static name => name is "Mark receivers" or "Reduce receivers" or "Cull light views")
        );
    }

    [Fact]
    public void TheLightViewsAreCulledWithNoMaskWhileTheShadersOfTheMaskBuild()
    {
        using RenderTestRun run = new();
        run.Api.ShaderStates["MarkReceivers"] = GpuState.Loading;
        CullInputs inputs = CreateInputs(run) with
        {
            Casters = CreateCasters([1, 2]) with { GpuViewCount = 2, MaskedViewCount = 2 },
        };

        Render(run, Create(run), inputs);

        CullConstants constants = run.Api.GetConstants<CullConstants>(run.GetPass("Cull light views"));
        Assert.True(constants.ReceiverMasks.IsNone);
    }

    [Fact]
    public void AChangedDetailToleranceReachesTheNextFrame()
    {
        using RenderTestRun run = new();
        DeferredRenderingSettings settings = new();
        CullingRenderer renderer = new(settings, run.Assets);
        CullInputs inputs = CreateInputs(run);
        Render(run, renderer, inputs);
        settings.DetailTolerance = 3;

        Render(run, renderer, inputs);

        CullConstants constants = run.Api.GetConstants<CullConstants>(run.GetPass("Cull instances early"));
        Assert.Equal(3, constants.DetailTolerance);
    }

    [Fact]
    public void AFullGpuGivesNoDrawLists()
    {
        using RenderTestRun run = new();
        CullInputs inputs = CreateInputs(run);
        run.Api.IsFull = true;

        DrawLists? lists = Render(run, Create(run), inputs);

        Assert.Null(lists);
    }

    private static CullingRenderer Create(RenderTestRun run) => new(new DeferredRenderingSettings(), run.Assets);

    private static CullInputs CreateInputs(RenderTestRun run) =>
        new(
            run.CreateView(new(64, 32)),
            run.CreateWorld(RenderTestRun.CreateBatch(BatchPhase.Opaque)),
            null,
            null,
            null,
            null
        );

    // Caster views with the texel sizes.
    private static CasterViews CreateCasters(float[] texels) =>
        new(new Matrix4x4[texels.Length], new GpuFrustum[texels.Length], texels);

    private static AuxiliaryViews CreateAuxiliary(float texel) =>
        new(new Matrix4x4[1], new GpuFrustum[1], new[] { texel });

    // Renders and presents a frame, whose passes the GPU keeps.
    private static DrawLists? Render(RenderTestRun run, CullingRenderer renderer, in CullInputs inputs)
    {
        DrawLists? lists = renderer.RenderDrawLists(run.BeginFrame(), run.Graph, inputs);
        run.Present();

        return lists;
    }

    // The pyramid, which the late culling reads in each frame.
    private static GpuTexture GetPyramid(RenderTestRun run) => new(run.GetPass("Cull instances late").Constants.Y);
}
