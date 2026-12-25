using Magic.DeferredRendering;
using Magic.Graphics.Output;
using Magic.Media;
using Magic.Projects;

namespace Magic.AmbientOcclusion;

public static class Registration
{
    public static void Register(GemDescription gem) =>
        gem.Settings(Contracts.Default.AmbientOcclusionSettings, "Rendering.AmbientOcclusion")
            .Provides(static services => new Renderer(services.Get<AmbientOcclusionSettings>(), services.Get<Assets>()))
            .DebugView(static _ => new SurfaceDebugView(
                "AmbientOcclusion",
                "Raw",
                "The visibility that CACAO gives each pixel, before the material.",
                SurfaceDebugView.SurfaceOcclusion,
                OutputMode.RawValue
            ))
            .Render<Renderer, GBuffer>(static part => part.RenderOcclusion);
}
