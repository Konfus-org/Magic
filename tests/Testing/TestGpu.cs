using Magic.Debugging;
using Magic.Graphics;
using Magic.Graphics.Api;
using Magic.Graphics.Graph;
using Magic.Graphics.Steps;
using Magic.Threading;
using Magic.Worlds;

namespace Magic.Testing;

/// <summary>
/// The frames of the render thread and the render graph, for the tests of what draws or holds things on the GPU.
/// </summary>
public static class TestGpu
{
    /// <summary>
    /// The frame of the render thread at the time <paramref name="sec"/>, with the index <paramref name="index"/>.
    /// </summary>
    public static RenderFrame CreateFrame(double sec, uint index = 0) =>
        new(
            new Frame
            {
                Index = index,
                AppSec = sec,
                AppDeltaSec = 0,
                SimSec = sec,
                SimDeltaSec = 0,
            },
            null,
            null,
            new RenderState(new Log(new FakeTime()))
        );

    /// <summary>
    /// A render graph whose resources <paramref name="api"/> gives.
    /// </summary>
    public static RenderGraph CreateGraph(IGraphicsApi api)
    {
        Log log = new(new FakeTime());
        RenderGraph graph = new(new RenderState(log), log);
        graph.Gpu = new GpuResources(api, new Threads(log), graph);

        return graph;
    }
}
