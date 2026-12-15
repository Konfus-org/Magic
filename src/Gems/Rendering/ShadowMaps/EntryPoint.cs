using Magic.Graphics.Output;
using Magic.Graphics.Resources;
using Magic.Media;
using Magic.Projects;
using Magic.Utils;

namespace Magic.ShadowMaps;

/// <summary>
/// The gem: the shadow maps, ported from Bevy.
/// </summary>
/// <remarks>
/// <see cref="Renderer"/> finds the views of the lights that cast shadows for each view, draws their maps after the
/// culling has kept what each one sees, and writes the shadows at each surface into the images that the shading reads.
/// </remarks>
public sealed class EntryPoint : Disposable, IGem
{
    /// <summary>
    /// Makes the gem's parts, and registers its debug views: <c>ShadowMaps.Cascades</c>, which the gem draws over the
    /// shading's base colour, and <c>ShadowMaps.SunVisibility</c>, which the shading draws from the image that the gem
    /// writes.
    /// </summary>
    public EntryPoint(ShadowMapsSettings settings, Assets assets, GpuResources gpu, DebugViews debugViews)
    {
        Settings = settings;
        Renderer = new Renderer(settings, assets, gpu);
        Track(debugViews.Register(Renderer.CascadesView));
        Track(debugViews.Register(Renderer.SunVisibilityView));
    }

    /// <summary>
    /// The sizes of the maps, the cascades and how many lights have a map, which the renderer reads each frame.
    /// </summary>
    public ShadowMapsSettings Settings { get; }

    public Renderer Renderer { get; }
}
