using Magic.DeferredRendering;
using Magic.Gem;
using Magic.Graphics.Output;
using Magic.Media;

namespace Magic.AmbientOcclusion;

public static class Registration
{
    public static void Register(GemRegistration gem) =>
        gem.Settings(JsonTypes.Default.AmbientOcclusionSettings, "Rendering.AmbientOcclusion")
            .Provides(static services => new Renderer(services.Get<AmbientOcclusionSettings>(), services.Get<Assets>()))
            .DebugView(static _ => new SurfaceDebugView(
                "AmbientOcclusion",
                "Visibility",
                "The visibility that CACAO gives each pixel, before the material.",
                SurfaceDebugView.SurfaceOcclusion,
                OutputMode.RawValue
            ))
            .Render<Renderer, GBuffer>(static part => part.RenderOcclusion);
}
