using Magic.DeferredRendering.Culling;
using Magic.Graphics.Api;
using Magic.Graphics.Graph;
using Magic.Graphics.Worlds;
using Magic.Testing;
using Xunit;

namespace Magic.DeferredRendering.Tests.Culling;

/// <summary>
/// The draw of a batch from a draw list. Each list holds the arguments of each draw of the world, and a count for each
/// batch.
/// </summary>
public sealed class DrawPassExtensionsTests
{
    [Fact]
    public void ABatchDrawsFromTheArgumentsAndTheCountOfItsList()
    {
        using RenderTestRun run = new();
        DrawBatch batch = RenderTestRun.CreateBatch(BatchPhase.Opaque) with { FirstDraw = 3, MaxDraws = 2 };
        DrawLists draws = run.CreateDraws(run.CreateWorld()) with { DrawCount = 10, BatchCount = 4 };
        run.BeginFrame();
        DrawPass pass = run.Graph.Draw("Draw", default, new GpuRenderTargets(), new GpuConstants(0), new(1));

        pass.DrawBatch(draws, list: 2, index: 1, batch);

        // The arguments of a draw are 20 bytes, and a count is 4.
        GpuCommand draw = Assert.Single(run.Present()).LastCommand;
        Assert.Equal((23ul * 20, 9ul * 4, 2u), (draw.Offset, draw.Offset2, draw.X));
    }

    [Fact]
    public void TheProxyOfABatchHasItsArgumentsAndItsCountInTheList()
    {
        using RenderTestRun run = new();
        DrawLists draws = run.CreateDraws(run.CreateWorld()) with { BatchCount = 4 };

        IndirectRange range = draws.GetProxyRange(list: 2, index: 1);

        // The arguments of a proxy are 16 bytes, and a count is 4.
        Assert.Equal(new IndirectRange(9 * 16, 9 * 4, 1), range);
    }
}
