using Magic.DeferredRendering;
using Magic.Graphics.Output;
using Magic.Graphics.Resources;
using Magic.Media;
using Magic.Projects;
using Magic.Utils;

namespace Magic.SkyOcclusion;

/// <summary>
/// The gem: its <see cref="Renderer"/> draws the height of the world from above around each view's camera, as its
/// <see cref="Settings"/> say, and writes the part of the sky's light that reaches each surface into the renderer's
/// <see cref="SurfaceImages.EnvironmentVisibility"/>.
/// </summary>
public sealed class EntryPoint : Disposable, IGem
{
    /// <summary>
    /// Makes the gem's parts, and registers its debug view, <c>SkyOcclusion.Visibility</c>, which a renderer's shading
    /// draws from the image that the gem writes.
    /// </summary>
    public EntryPoint(SkyOcclusionSettings settings, Assets assets, GpuResources gpu, DebugViews debugViews)
    {
        Settings = settings;
        Renderer = new Renderer(settings, assets, gpu);
        Track(
            debugViews.Register(
                new SurfaceDebugView(
                    "SkyOcclusion",
                    "Visibility",
                    "The part of the sky's diffuse light that reaches each surface, after each gem that writes it, "
                        + "from black for none to white for all.",
                    SurfaceDebugView.EnvironmentVisibility,
                    OutputMode.RawValue
                )
            )
        );
    }

    /// <summary>
    /// The extent and the size of the map, which the renderer reads each frame. Game thread.
    /// </summary>
    public SkyOcclusionSettings Settings { get; }

    public Renderer Renderer { get; }
}
