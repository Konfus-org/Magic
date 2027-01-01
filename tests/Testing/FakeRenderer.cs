using Magic.Gem;
using Magic.Graphics.Api;
using Magic.Graphics.Features;
using Magic.Graphics.Graph;
using Magic.Graphics.Output;
using Magic.Graphics.Views;
using Magic.Graphics.Worlds;

namespace Magic.Testing;

/// <summary>
/// A renderer that gives a picture of each view with nothing in it, and keeps the views that it got.
/// </summary>
/// <remarks>
/// Core shows no view, and takes no part in a load of the world, in a run where no gem makes the picture.
/// </remarks>
public sealed class FakeRenderer
{
    private readonly List<RenderView> _views = [];

    /// <summary>
    /// Each view that the renderer drew, the first first.
    /// </summary>
    public IReadOnlyList<RenderView> Views => _views;

    /// <summary>
    /// The world on the GPU that the renderer got last; null before the first frame.
    /// </summary>
    public GpuWorld? World { get; private set; }

    /// <summary>
    /// The view that the renderer asks for in each frame beside the views of the cameras; null for none.
    /// </summary>
    public CaptureView? Capture { get; init; }

    /// <summary>
    /// Registers the renderer as a gem does.
    /// </summary>
    public void Register(GemRegistration gem) =>
        gem.Provides(_ => this)
            .Render<FakeRenderer, GpuWorld, CaptureViews>(static part => part.AskForCapture)
            .Render<FakeRenderer, RenderView, Picture>(static part => part.Paint);

    private CaptureViews? AskForCapture(in RenderFrame frame, RenderGraph graph, in GpuWorld world)
    {
        World = world;

        return Capture is { } capture ? new CaptureViews(new[] { capture }) : null;
    }

    private Picture? Paint(in RenderFrame frame, RenderGraph graph, in RenderView view)
    {
        _views.Add(view);
        GpuTexture lit = graph.GetTexture(
            frame,
            new TextureDescription(
                new ResourceHandle<GpuTexture>("Lit"),
                view.Size.Width,
                view.Size.Height,
                GpuFormat.R16G16B16A16Sfloat
            )
        );

        return new Picture(lit, view.Size);
    }
}
