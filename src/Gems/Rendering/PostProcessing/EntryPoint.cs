using System.Diagnostics.Metrics;
using System.Linq;
using Magic.Graphics.Resources;
using Magic.Graphics.Shaders;
using Magic.Media;
using Magic.Projects;
using Magic.Utils;

namespace Magic.PostProcessing;

/// <summary>
/// The gem: the effects of the world's volumes, and the post effects, ported from Bevy.
/// </summary>
/// <remarks>
/// <see cref="Effects"/> finds the effects of the world's volumes for each view, and applies the point effects to the
/// surfaces of the view. <see cref="Renderer"/> takes each view's HDR picture to the picture for the display.
/// </remarks>
public sealed class EntryPoint : Disposable, IGem
{
    private readonly Meter _meter = new("Magic.Gems.PostProcessing");

    public EntryPoint(GpuResources gpu, GpuMaterials materials, IShaderCompiler compiler, Assets assets)
    {
        Effects = new VolumeEffects(gpu, materials, compiler, assets);
        Renderer = new Renderer(gpu, assets);
        _meter.CreateObservableGauge(
            "magic.gems.post_processing.middle_grey",
            () =>
                Renderer.MiddleGreys.Select(view => new Measurement<double>(
                    view.Value,
                    new KeyValuePair<string, object?>("magic.gems.post_processing.view", $"view {view.Key}")
                )),
            "nit",
            "The light that the eye adaptation of each view shows as middle grey."
        );
        Track(_meter);
    }

    public VolumeEffects Effects { get; }

    public Renderer Renderer { get; }
}
