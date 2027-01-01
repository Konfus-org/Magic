using Magic.Graphics.Api;
using Magic.Graphics.Shaders;
using Magic.Graphics.Worlds;
using Magic.Testing;
using Xunit;

namespace Magic.DeferredRendering.Tests;

/// <summary>
/// The shaders that draw a batch into a depth texture. Only a masked batch runs its material, to cut out its shadow.
/// </summary>
public sealed class DepthShadersTests
{
    [Fact]
    public void AMaskedBatchRunsItsMaterial()
    {
        using RenderTestRun run = new();
        DepthShaders depth = Create(run);
        DrawBatch batch = RenderTestRun.CreateBatch(BatchPhase.Masked, "Leaves");

        DrawShaders shaders = depth.Get(batch, CullMode.Back, isDepthClamped: false);

        Assert.Equal([batch.Material], shaders.Pixel.TypeArguments);
    }

    [Fact]
    public void TheOpaqueBatchesOfTwoMaterialsShareTheirShaders()
    {
        using RenderTestRun run = new();
        DepthShaders depth = Create(run);
        DrawShaders wood = depth.Get(RenderTestRun.CreateBatch(BatchPhase.Opaque, "Wood"), CullMode.Back, false);

        DrawShaders stone = depth.Get(RenderTestRun.CreateBatch(BatchPhase.Opaque, "Stone"), CullMode.Back, false);

        Assert.Equal(wood, stone);
    }

    [Theory]
    [InlineData(CullMode.None, false)]
    [InlineData(CullMode.Back, true)]
    public void TheSidesAndTheClampOfTheAskReachTheDraw(CullMode cull, bool isDepthClamped)
    {
        using RenderTestRun run = new();
        DepthShaders depth = Create(run);
        DrawBatch batch = RenderTestRun.CreateBatch(BatchPhase.Opaque);
        depth.Get(batch, CullMode.Back, isDepthClamped: false);

        DrawShaders shaders = depth.Get(batch, cull, isDepthClamped);

        Assert.Equal((cull, isDepthClamped), (shaders.Cull, shaders.HasDepthClamp));
    }

    private static DepthShaders Create(RenderTestRun run) =>
        new(run.Assets, ShaderEntry.Create(run.Assets, "Mesh", "DrawVertex", ShaderStage.Vertex));
}
