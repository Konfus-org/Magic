using Magic.DeferredRendering;
using Magic.DeferredRendering.Culling;
using Magic.Gem;
using Magic.Graphics.Output;
using Magic.Graphics.Views;
using Magic.Graphics.Worlds;
using Magic.Media;

namespace Magic.SkyOcclusion;

public static class Registration
{
    public static void Register(GemRegistration gem) =>
        gem.Settings(JsonTypes.Default.SkyOcclusionSettings, "Rendering.SkyOcclusion")
            .Provides(static services => new Renderer(services.Get<SkyOcclusionSettings>(), services.Get<Assets>()))
            .DebugView(static _ => new SurfaceDebugView(
                "SkyOcclusion",
                "Visibility",
                "The part of the sky's diffuse light that reaches each surface, after each gem that writes it, "
                    + "from black for none to white for all.",
                SurfaceDebugView.EnvironmentVisibility,
                OutputMode.RawValue
            ))
            .Render<Renderer, SkyOcclusionViewInputs, AuxiliaryViews>(
                static part => part.RenderTopView,
                static inputs => new(inputs.Get<RenderView>(), inputs.Get<GpuWorld>())
            )
            .Render<Renderer, SkyOcclusionSurfaceInputs>(
                static part => part.RenderOcclusion,
                static inputs =>
                    new(
                        inputs.Get<GBuffer>(),
                        inputs.Get<GpuWorld>(),
                        inputs.Get<AuxiliaryViews>(),
                        inputs.Get<DrawLists>()
                    )
            );
}
