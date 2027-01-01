using Magic.Debugging;
using Magic.Graphics;
using Magic.Graphics.Api;
using Magic.Graphics.Features;
using Magic.Graphics.Graph;
using Magic.Graphics.Shaders;
using Magic.Media;
using Magic.Threading;

namespace Magic.Testing;

/// <summary>
/// The frames of the render thread and the render graph, for the tests of what draws or holds things on the GPU.
/// </summary>
public static class TestGpu
{
    // The meters of the resources that a test makes with no run. They last for the process, because no run ends them.
    private static readonly Metrics _metrics = new();

    /// <summary>
    /// The frame of the render thread at the time <paramref name="sec"/>, with the index <paramref name="index"/>.
    /// </summary>
    public static RenderFrame CreateFrame(double sec, uint index = 0) =>
        new(TestRun.CreateFrame(sec, index), null, null, new RenderState(new Log(new FakeTime())));

    /// <summary>
    /// The shader <paramref name="name"/> of one module, whose file no run has.
    /// </summary>
    public static ShaderEntry CreateEntry(string name = "Fill", ShaderStage stage = ShaderStage.Compute) =>
        new()
        {
            Module = new AssetHandle<Shader>(1),
            Name = name,
            Stage = stage,
        };

    /// <summary>
    /// A render graph whose resources <paramref name="api"/> gives.
    /// </summary>
    public static RenderGraph CreateGraph(IGraphicsApi api)
    {
        Log log = new(new FakeTime());
        RenderGraph graph = new(new RenderState(log), log);
        graph.Gpu = new GpuResources(api, new Threads(log), graph, _metrics);

        return graph;
    }

    // The resources that api gives, for a part that takes no graph.
    internal static GpuResources CreateResources(IGraphicsApi api, Threads threads, Log log) =>
        new(api, threads, new RenderGraph(new RenderState(log), log), _metrics);
}
