using System.Linq;
using System.Numerics;
using Magic.DeferredRendering.Culling;
using Magic.Graphics.Api;
using Magic.Graphics.Steps;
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
        using StepRun run = new();
        run.Api.ShaderStates["ScatterInstances"] = GpuState.Loading;

        DrawLists? lists = Render(run, Create(run), CreateInputs(run));

        Assert.Null(lists);
    }

    [Fact]
    public void AShaderThatBuildsIsNoFailure()
    {
        using StepRun run = new();
        run.Api.ShaderStates["ScatterInstances"] = GpuState.Loading;
        RenderFrame frame = run.BeginFrame();

        Create(run).RenderDrawLists(frame, run.Graph, CreateInputs(run));

        Assert.Equal([], frame.Failures);
    }

    [Fact]
    public void AWorldWithMoreInstancesThanASlotCanNameFailsTheFrame()
    {
        using StepRun run = new();
        CullInputs inputs = CreateInputs(run);
        inputs = inputs with { World = inputs.World with { InstanceCount = 1 << 24 } };
        RenderFrame frame = run.BeginFrame();

        Create(run).RenderDrawLists(frame, run.Graph, inputs);

        Assert.Equal([(RenderFailureKind.Resource, "The world was not culled")], frame.Failures);
    }

    [Fact]
    public void ThePyramidHasThePowerOfTwoBelowEachSideOfTheView()
    {
        using StepRun run = new();
        CullInputs inputs = CreateInputs(run) with { View = run.CreateView(new(100, 60)) };

        Render(run, Create(run), inputs);

        TextureDescription pyramid = run.Api.GetDescription(GetPyramid(run));
        Assert.Equal((64, 32, 7), (pyramid.Width, pyramid.Height, pyramid.LevelCount));
    }

    [Fact]
    public void TheFirstFrameCullsAgainstNoPyramid()
    {
        using StepRun run = new();

        Render(run, Create(run), CreateInputs(run));

        Assert.Equal(0u, GetPass(run, "Cull instances early").Constants.Y);
    }

    [Fact]
    public void AFrameCullsAgainstThePyramidOfTheFrameBefore()
    {
        using StepRun run = new();
        CullingRenderer renderer = Create(run);
        CullInputs inputs = CreateInputs(run);
        Render(run, renderer, inputs);

        Render(run, renderer, inputs);

        Assert.Equal(GetPyramid(run).Id, GetPass(run, "Cull instances early").Constants.Y);
    }

    [Fact]
    public void AFrameAfterAFlushCullsAgainstNoPyramid()
    {
        using StepRun run = new();
        CullingRenderer renderer = Create(run);
        CullInputs inputs = CreateInputs(run);
        Render(run, renderer, inputs);
        run.Flush();

        Render(run, renderer, inputs);

        Assert.Equal(0u, GetPass(run, "Cull instances early").Constants.Y);
    }

    [Fact]
    public void TheInstancesAreCulledInGroupsOf64()
    {
        using StepRun run = new();
        CullInputs inputs = CreateInputs(run);
        inputs = inputs with { World = inputs.World with { InstanceCount = 129 } };

        Render(run, Create(run), inputs);

        Assert.Equal(3u, GetPass(run, "Cull instances early").LastCommand.X);
    }

    [Fact]
    public void AFrameWithNoViewOfALightCullsNone()
    {
        using StepRun run = new();

        Render(run, Create(run), CreateInputs(run));

        Assert.DoesNotContain("Cull light views", run.Api.Passes.GetNames());
    }

    [Fact]
    public void TheAuxiliaryListsComeAfterTheListsOfTheCasters()
    {
        using StepRun run = new();
        CullInputs inputs = CreateInputs(run) with { Casters = CreateCasters([1, 2]), Auxiliary = CreateAuxiliary(3) };

        DrawLists? lists = Render(run, Create(run), inputs);

        Assert.Equal(DrawLists.FirstCasterList + 2, lists?.FirstAuxiliaryList);
    }

    [Fact]
    public void TheCullingGetsTheTexelsOfTheCastersThenOfTheAuxiliaryViews()
    {
        using StepRun run = new();
        CullInputs inputs = CreateInputs(run) with { Casters = CreateCasters([1, 2]), Auxiliary = CreateAuxiliary(3) };

        Render(run, Create(run), inputs);

        CullConstants constants = run.Api.GetConstants<CullConstants>(GetPass(run, "Cull light views"));
        Assert.Equal([1f, 2f, 3f], run.Api.GetRows<float>(constants.LightTexels.Id)[..3]);
    }

    [Fact]
    public void EachViewOfALightIsCulled()
    {
        using StepRun run = new();
        CullInputs inputs = CreateInputs(run) with { Casters = CreateCasters([1, 2]), Auxiliary = CreateAuxiliary(3) };

        Render(run, Create(run), inputs);

        Assert.Equal(3u, GetPass(run, "Cull light views").LastCommand.Y);
    }

    [Fact]
    public void ACasterThatIsNotMaskedMarksNoReceivers()
    {
        using StepRun run = new();
        CullInputs inputs = CreateInputs(run) with { Casters = CreateCasters([1, 2]) };

        Render(run, Create(run), inputs);

        Assert.DoesNotContain("Mark receivers", run.Api.Passes.GetNames());
    }

    [Fact]
    public void TheReceiversAreMarkedBeforeTheLightViewsAreCulled()
    {
        using StepRun run = new();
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
        using StepRun run = new();
        run.Api.ShaderStates["MarkReceivers"] = GpuState.Loading;
        CullInputs inputs = CreateInputs(run) with
        {
            Casters = CreateCasters([1, 2]) with { GpuViewCount = 2, MaskedViewCount = 2 },
        };

        Render(run, Create(run), inputs);

        CullConstants constants = run.Api.GetConstants<CullConstants>(GetPass(run, "Cull light views"));
        Assert.True(constants.ReceiverMasks.IsNone);
    }

    [Fact]
    public void AChangedDetailToleranceReachesTheNextFrame()
    {
        using StepRun run = new();
        DeferredRenderingSettings settings = new();
        CullingRenderer renderer = new(settings, run.Assets);
        CullInputs inputs = CreateInputs(run);
        Render(run, renderer, inputs);
        settings.DetailTolerance = 3;

        Render(run, renderer, inputs);

        CullConstants constants = run.Api.GetConstants<CullConstants>(GetPass(run, "Cull instances early"));
        Assert.Equal(3, constants.DetailTolerance);
    }

    [Fact]
    public void AFullGpuGivesNoDrawLists()
    {
        using StepRun run = new();
        CullInputs inputs = CreateInputs(run);
        run.Api.IsFull = true;

        DrawLists? lists = Render(run, Create(run), inputs);

        Assert.Null(lists);
    }

    private static CullingRenderer Create(StepRun run) => new(new DeferredRenderingSettings(), run.Assets);

    private static CullInputs CreateInputs(StepRun run) =>
        new(
            run.CreateView(new(64, 32)),
            run.CreateWorld(StepRun.CreateBatch(BatchPhase.Opaque)),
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
    private static DrawLists? Render(StepRun run, CullingRenderer renderer, in CullInputs inputs)
    {
        DrawLists? lists = renderer.RenderDrawLists(run.BeginFrame(), run.Graph, inputs);
        run.Present();

        return lists;
    }

    private static GpuPass GetPass(StepRun run, string name) =>
        Assert.Single(run.Api.Passes, pass => pass.Name == name);

    // The pyramid, which the late culling reads in each frame.
    private static GpuTexture GetPyramid(StepRun run) => new(GetPass(run, "Cull instances late").Constants.Y);
}
