using Magic.Graphics;
using Magic.Media;

namespace Magic.DeferredRendering;

/// <summary>
/// Clears targets with no draw: a pass whose targets clear as it begins, and that draws nothing.
/// </summary>
internal sealed class Clears(Assets assets, IGraphicsApi gpu)
{
    private readonly Fullscreen _fullscreen = new(assets, gpu);

    public void Clear(RenderGraph graph, in GpuRenderTargets targets, RenderStage stage)
    {
        if (!_fullscreen.Prepare(graph))
            return;

        DrawShaders shaders = _fullscreen.GetShaders("EncodeOutputPixel", BlendMode.Opaque) with
        {
            Depth = targets.Depth is null ? DepthMode.None : DepthMode.Always,
        };
        graph.Draw("Clear", shaders, targets, new GpuConstants(0), stage).DrawIndexed(_fullscreen.Indices, []);
    }
}
