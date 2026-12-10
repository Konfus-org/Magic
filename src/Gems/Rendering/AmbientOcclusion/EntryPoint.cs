using Magic.Graphics;
using Magic.Media;
using Magic.Projects;
using Magic.Utils;

namespace Magic.AmbientOcclusion;

/// <summary>
/// The gem: its <see cref="Renderer"/> finds the ambient occlusion of each view with XeGTAO, and writes it into
/// Core's <see cref="SurfaceImages.SurfaceOcclusion"/>, which a renderer reads.
/// </summary>
public sealed class EntryPoint : Disposable, IGem
{
    /// <summary>
    /// Makes the gem's parts, and registers its debug views, <c>AmbientOcclusion.Raw</c> and
    /// <c>AmbientOcclusion.BentNormal</c>, which a renderer's shading draws from the image that the gem writes.
    /// </summary>
    public EntryPoint(Assets assets, IGraphicsApi gpu, DebugViews debugViews)
    {
        Renderer = new Renderer(assets, gpu);
        Track(
            debugViews.Register(
                new DebugView(
                    "AmbientOcclusion",
                    "Raw",
                    "The visibility that XeGTAO gives each pixel, before the material."
                )
                {
                    Surface = new SurfaceDebugView(SurfaceDebugView.SurfaceOcclusion, SurfaceDebugKind.SurfaceValue),
                }
            )
        );
        Track(
            debugViews.Register(
                new DebugView(
                    "AmbientOcclusion",
                    "BentNormal",
                    "XeGTAO's bent normal in the world, each axis from -1 to 1 as 0 to 1."
                )
                {
                    Surface = new SurfaceDebugView(SurfaceDebugView.BentNormal, SurfaceDebugKind.SurfaceValue),
                }
            )
        );
    }

    public Renderer Renderer { get; }
}
