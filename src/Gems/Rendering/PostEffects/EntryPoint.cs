using System.Diagnostics.Metrics;
using Magic.Assets;
using Magic.Graphics;
using Magic.Projects;
using Magic.Utils;

namespace Magic.PostEffects;

/// <summary>
/// The gem: the post effects of the forward renderer, ported from Bevy.
/// </summary>
/// <remarks>
/// <see cref="Renderer"/> takes each view's HDR picture to the picture for the display. <see cref="Importer"/> reads
/// the tonemap's LUT.
/// </remarks>
public sealed class EntryPoint : Disposable, IGem
{
    private readonly Meter _meter = new("Magic.Gems.PostEffects");

    public EntryPoint(IGraphicsApi gpu, AssetManager assets)
    {
        Renderer = new Renderer(gpu, assets);
        _meter.CreateObservableGauge(
            "magic.gems.post_effects.middle_grey",
            () => Renderer.MiddleGrey,
            "nit",
            "The light that the first view's eye adaptation shows as middle grey."
        );
        Track(_meter);
    }

    public Renderer Renderer { get; }

    public Importer Importer { get; } = new Importer();
}
