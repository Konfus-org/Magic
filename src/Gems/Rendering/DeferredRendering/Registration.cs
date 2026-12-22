using Magic.DeferredRendering.Culling;
using Magic.Graphics.Output;
using Magic.Graphics.Views;
using Magic.Graphics.Worlds;
using Magic.Media;
using Magic.Projects;

namespace Magic.DeferredRendering;

public static class Registration
{
    public static void Register(GemDescription gem)
    {
        foreach (DebugView view in DeferredDebugViews.Views)
        {
            gem.DebugView(_ => view);
        }

        gem.Settings(Contracts.Default.DeferredRenderingSettings, "Rendering")
            .Settings(Contracts.Default.LightShadowSettings, "Rendering.Shadows")
            .Asset<LookupTable>()
            .Provides(static _ => new Importer())
            .Provides(static services => new Renderer(services.Get<LightShadowSettings>(), services.Get<Assets>()))
            .Provides(static services => new Culling.Renderer(
                services.Get<DeferredRenderingSettings>(),
                services.Get<Assets>()
            ))
            .Render<GpuWorld, WorldLights>(static services => services.Get<Renderer>())
            .Render<DrawInputs, GBuffer>(
                static services => services.Get<Renderer>(),
                static inputs => new(inputs.Get<RenderView>(), inputs.Get<GpuWorld>(), inputs.Get<DrawLists>())
            )
            .Render<LightInputs, Picture>(
                static services => services.Get<Renderer>(),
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
            .Render(
                static services => services.Get<Culling.Renderer>(),
                static inputs =>
                    new(
                        inputs.Get<RenderView>(),
                        inputs.Get<GpuWorld>(),
                        inputs.Find<CasterViews>(),
                        inputs.Find<MeshLods>(),
                        inputs.Find<AuxiliaryViews>(),
                        inputs.Find<MeshProxies>()
                    )
            );
    }
}
