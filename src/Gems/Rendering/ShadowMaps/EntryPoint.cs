using Magic.Assets;
using Magic.Graphics;
using Magic.Projects;
using Magic.Utils;

namespace Magic.ShadowMaps;

/// <summary>
/// The gem: the shadow maps of the forward renderer, ported from Bevy.
/// </summary>
/// <remarks>
/// <see cref="Renderer"/> finds the views of the lights that cast shadows for each view, and draws their maps after
/// the culling has kept what each one sees.
/// </remarks>
public sealed class EntryPoint : Disposable, IGem
{
    /// <summary>
    /// Makes the gem's parts, and registers its debug views, <c>ShadowMaps.Cascades</c>, which the forward pass draws from the
    /// gem's seam.
    /// </summary>
    public EntryPoint(ShadowMapsSettings settings, AssetManager assets, IGraphicsApi gpu, DebugViews debugViews)
    {
        Settings = settings;
        Renderer = new Renderer(settings, assets, gpu);
        Track(
            debugViews.Register(
                new DebugView(
                    "ShadowMaps",
                    "Cascades",
                    DebugViewStage.Data,
                    "The sun's cascade that shadows each surface, a hue for each, as Bevy's cascade view."
                )
            )
        );
    }

    /// <summary>
    /// The sizes of the maps, the cascades and how many lights have a map, which the renderer reads each frame.
    /// </summary>
    public ShadowMapsSettings Settings { get; }

    public Renderer Renderer { get; }
}
