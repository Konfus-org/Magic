using Magic.Assets;
using Magic.Graphics;
using Magic.Projects;
using Magic.Utils;

namespace Magic.SkyOcclusion;

/// <summary>
/// The gem: its <see cref="Renderer"/> draws the height of the scene from above around each view's camera, as its
/// <see cref="Settings"/> say, and the forward renderer dims the sky's light under it.
/// </summary>
public sealed class EntryPoint : Disposable, IGem
{
    /// <summary>
    /// Makes the gem's parts, and registers its debug views, <c>SkyOcclusion.Visibility</c>, which the forward pass draws from the
    /// gem's seam.
    /// </summary>
    public EntryPoint(SkyOcclusionSettings settings, AssetManager assets, IGraphicsApi gpu, DebugViews debugViews)
    {
        Settings = settings;
        Renderer = new Renderer(settings, assets, gpu);
        Track(
            debugViews.Register(
                new DebugView(
                    "SkyOcclusion",
                    "Visibility",
                    DebugViewStage.Data,
                    "How much of the sky each surface sees, from black for none to white for all."
                )
            )
        );
    }

    /// <summary>
    /// The size of the map and the fade of the sky, which the renderer reads each frame. Game thread.
    /// </summary>
    public SkyOcclusionSettings Settings { get; }

    public Renderer Renderer { get; }
}
