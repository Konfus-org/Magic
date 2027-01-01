using Magic.DeferredRendering;
using Magic.DeferredRendering.Culling;
using Magic.Gem;
using Magic.Graphics.Views;
using Magic.Graphics.Worlds;
using Magic.Media;

namespace Magic.ShadowMaps;

public static class Registration
{
    public static void Register(GemRegistration gem) =>
        gem.Settings(JsonTypes.Default.ShadowMapsSettings, "Rendering.Shadows")
            .Provides(static services => new Renderer(
                services.Get<ShadowMapsSettings>(),
                services.Get<LightShadowSettings>(),
                services.Get<Assets>()
            ))
            .Render<Renderer, ShadowViewInputs, CasterViews>(
                static part => part.RenderCasterViews,
                static inputs =>
                    new(
                        inputs.Get<RenderView>(),
                        inputs.Get<GpuWorld>(),
                        inputs.Get<WorldLights>(),
                        inputs.Find<CasterViews>(),
                        inputs.Find<MeshProxies>()
                    )
            )
            .Render<Renderer, ShadowDrawInputs, DrawnShadowMaps>(
                static part => part.RenderShadowMaps,
                static inputs =>
                    new(
                        inputs.Get<RenderView>(),
                        inputs.Get<GpuWorld>(),
                        inputs.Get<WorldLights>(),
                        inputs.Get<CasterViews>(),
                        inputs.Get<DrawLists>()
                    )
            )
            .Render<Renderer, ShadowSurfaceInputs>(
                static part => part.RenderShadows,
                static inputs => new(inputs.Get<GBuffer>(), inputs.Get<WorldLights>(), inputs.Find<DrawnShadowMaps>())
            );
}
