using Magic.Graphics.Output;
using Magic.Media;
using Magic.Projects;
using Magic.Utils;

namespace Magic.CascadedShadows;

/// <summary>
/// The gem: the shadow of the directional light, the sun or the moon, in cascades, ported from Bevy.
/// </summary>
/// <remarks>
/// <see cref="Renderer"/> fits the cascades of the sun to each view on the GPU, draws their maps after the culling has
/// kept what each one sees, and writes the sun's shadow at each surface into the image that the shading reads.
/// </remarks>
public sealed class EntryPoint : Disposable, IGem
{
    /// <summary>
    /// Makes the gem's parts, and registers its debug views: <c>CascadedShadows.Cascades</c>, which the gem draws over
    /// the shading's base colour, and <c>CascadedShadows.SunVisibility</c>, which the shading draws from the image that
    /// the gem writes.
    /// </summary>
    public EntryPoint(CascadedShadowsSettings settings, Assets assets, DebugViews debugViews)
    {
        Settings = settings;
        Renderer = new Renderer(settings, assets);
        Track(debugViews.Register(Renderer.CascadesView));
        Track(debugViews.Register(Renderer.SunVisibilityView));
    }

    /// <summary>
    /// The size of the maps, the reach of the cascades and the screen-space shadow, which the renderer reads each
    /// frame.
    /// </summary>
    public CascadedShadowsSettings Settings { get; }

    public Renderer Renderer { get; }
}
