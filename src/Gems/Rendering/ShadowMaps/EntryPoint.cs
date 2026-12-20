using Magic.DeferredRendering;
using Magic.Media;
using Magic.Projects;
using Magic.Utils;

namespace Magic.ShadowMaps;

/// <summary>
/// The gem: the shadow maps of the point, spot and rect lights of each view, ported from Bevy.
/// </summary>
/// <remarks>
/// <see cref="Renderer"/> makes the views of the lights that cast shadows, draws their maps after the culling has kept
/// what each one sees, and writes the shadows at each surface into the image that the shading reads.
/// </remarks>
public sealed class EntryPoint(ShadowMapsSettings settings, DeferredRenderingSettings deferred, Assets assets)
    : Disposable,
        IGem
{
    /// <summary>
    /// The size, the count and the reach of the maps, which the renderer reads each frame.
    /// </summary>
    public ShadowMapsSettings Settings { get; } = settings;

    public Renderer Renderer { get; } = new Renderer(settings, deferred, assets);
}
