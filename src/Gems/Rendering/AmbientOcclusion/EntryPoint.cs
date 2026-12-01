using Magic.Assets;
using Magic.Graphics;
using Magic.Projects;
using Magic.Utils;

namespace Magic.AmbientOcclusion;

/// <summary>
/// The gem: its <see cref="Renderer"/> finds the ambient occlusion of each view with XeGTAO, as its
/// <see cref="Settings"/> say, and the forward renderer reads it.
/// </summary>
public sealed class EntryPoint : Disposable, IGem
{
    /// <summary>
    /// Makes the gem's parts, and registers its debug views, <c>AmbientOcclusion.Raw</c> and <c>AmbientOcclusion.BentNormal</c>, which the forward pass draws from the
    /// gem's seam.
    /// </summary>
    public EntryPoint(AmbientOcclusionSettings settings, AssetManager assets, IGraphicsApi gpu, DebugViews debugViews)
    {
        Settings = settings;
        Renderer = new Renderer(settings, assets, gpu);
        Track(
            debugViews.Register(
                new DebugView(
                    "AmbientOcclusion",
                    "Raw",
                    DebugViewStage.Data,
                    "The visibility that XeGTAO gives each pixel, before the material."
                )
            )
        );
        Track(
            debugViews.Register(
                new DebugView(
                    "AmbientOcclusion",
                    "BentNormal",
                    DebugViewStage.Data,
                    "XeGTAO's bent normal in the world, each axis from -1 to 1 as 0 to 1."
                )
            )
        );
    }

    /// <summary>
    /// How XeGTAO finds the ambient occlusion, which the renderer reads each frame. Game thread.
    /// </summary>
    public AmbientOcclusionSettings Settings { get; }

    public Renderer Renderer { get; }
}
