using Magic.Graphics.Output;
using Magic.Media;
using Magic.Utils;

namespace Magic.CascadedShadows;

/// <summary>
/// The gem: the shadow of the directional light, the sun or the moon, in cascades, ported from Bevy.
/// </summary>
/// <remarks>
/// <see cref="Renderer"/> fits the cascades of the sun to each view on the GPU, draws their maps after the culling has
/// kept what each one sees, and writes the sun's shadow at each surface into the image that the shading reads.
/// </remarks>
public sealed class EntryPoint : Disposable
{
    /// <summary>
    /// Makes the gem's parts, and registers its debug views: <c>CascadedShadows.Cascades</c>, which the gem draws over
    /// the shading's base colour, and <c>CascadedShadows.SunVisibility</c>, which the shading draws from the image that
    /// the gem writes.
    /// </summary>
    public EntryPoint(CascadedShadowsSettings settings, Assets assets, DebugViews debugViews)
    {
        Renderer = new Renderer(settings, assets);
        Track(debugViews.Register(Renderer.CascadesView));
        Track(debugViews.Register(Renderer.SunVisibilityView));
    }

    public Renderer Renderer { get; }
}
