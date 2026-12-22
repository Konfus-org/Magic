using Magic.DeferredRendering;
using Magic.DeferredRendering.Culling;
using Magic.Graphics.Views;
using Magic.Graphics.Worlds;
using Magic.Media;
using Magic.Projects;

namespace Magic.ShadowMaps;

public static class Gem
{
    public static void Register(GemBuilder gem)
    {
        gem.Json(ShadowMapsJson.Default);
        gem.Settings<ShadowMapsSettings>(new("Rendering.Shadows"));
        gem.EntryPoint(static services => new EntryPoint(
                services.Get<ShadowMapsSettings>(),
                services.Get<DeferredRenderingSettings>(),
                services.Get<Assets>()
            ))
            .Step<ShadowInputs, CasterViews>(
                static made => made.Renderer,
                static inputs =>
                    new(
                        inputs.Get<RenderView>(),
                        inputs.Get<GpuWorld>(),
                        inputs.Get<WorldLights>(),
                        inputs.Find<CasterViews>(),
                        inputs.Find<MeshProxies>()
                    )
            )
            .Step<ShadowDrawInputs, DrawnShadowMaps>(
                static made => made.Renderer,
                static inputs =>
                    new(
                        inputs.Get<RenderView>(),
                        inputs.Get<GpuWorld>(),
                        inputs.Get<WorldLights>(),
                        inputs.Get<CasterViews>(),
                        inputs.Get<DrawLists>()
                    )
            )
            .StepFrom(
                static made => made.Renderer,
                static inputs => new(inputs.Get<GBuffer>(), inputs.Get<WorldLights>(), inputs.Find<DrawnShadowMaps>())
            );
    }
}
