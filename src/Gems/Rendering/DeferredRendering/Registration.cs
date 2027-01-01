using Magic.Debugging;
using Magic.DeferredRendering.Culling;
using Magic.Gem;
using Magic.Graphics.Output;
using Magic.Graphics.Views;
using Magic.Graphics.Worlds;
using Magic.Media;

namespace Magic.DeferredRendering;

public static class Registration
{
    public static void Register(GemRegistration gem)
    {
        foreach (DebugView view in DeferredDebugViews.Views)
        {
            gem.DebugView(_ => view);
        }

        gem.Settings(JsonTypes.Default.DeferredRenderingSettings, "Rendering")
            .Settings(JsonTypes.Default.LightShadowSettings, "Rendering.Shadows")
            .Asset<LookupTable>()
            .Provides(static _ => new Importer())
            .Provides(static services => new Renderer(
                services.Get<LightShadowSettings>(),
                services.Get<Assets>(),
                services.Get<Log>()
            ))
            .Provides(static services => new Culling.Renderer(
                services.Get<DeferredRenderingSettings>(),
                services.Get<Assets>()
            ))
            .Render<Renderer, GpuWorld, WorldLights>(static part => part.RenderLightRows)
            .Render<Renderer, SurfaceDrawInputs, GBuffer>(
                static part => part.RenderSurfaces,
                static inputs => new(inputs.Get<RenderView>(), inputs.Get<GpuWorld>(), inputs.Get<DrawLists>())
            )
            .Render<Renderer, LightInputs, Picture>(
                static part => part.RenderLight,
                static inputs =>
                    new(
                        inputs.Get<GBuffer>(),
                        inputs.Get<GpuWorld>(),
                        inputs.Get<WorldLights>(),
                        inputs.Get<DrawLists>(),
                        inputs.Find<EnvironmentLight>(),
                        inputs.Find<ReflectionProbes>()
                    )
            )
            .Render<Culling.Renderer, CullInputs, DrawLists>(
                static part => part.RenderDrawLists,
                static inputs =>
                    new(
                        inputs.Get<RenderView>(),
                        inputs.Get<GpuWorld>(),
                        inputs.Find<CasterViews>(),
                        inputs.Find<MeshLevels>(),
                        inputs.Find<AuxiliaryViews>(),
                        inputs.Find<MeshProxies>()
                    )
            );
    }
}
