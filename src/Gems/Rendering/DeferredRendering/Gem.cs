using Magic.DeferredRendering.Culling;
using Magic.Graphics.Output;
using Magic.Graphics.Views;
using Magic.Graphics.Worlds;
using Magic.Media;
using Magic.Projects;

namespace Magic.DeferredRendering;

public static class Gem
{
    public static void Register(GemBuilder gem)
    {
        gem.Json(DeferredRenderingJson.Default);
        gem.Settings<DeferredRenderingSettings>(
            new("Rendering")
            {
                Categories = new Dictionary<string, string>
                {
                    [nameof(DeferredRenderingSettings.MaxPointMaps)] = "Rendering.Shadows",
                    [nameof(DeferredRenderingSettings.MaxSpotMaps)] = "Rendering.Shadows",
                },
            }
        );
        gem.Asset<LookupTable>();
        gem.EntryPoint(static services => new EntryPoint(
                services.Get<DeferredRenderingSettings>(),
                services.Get<Assets>(),
                services.Get<DebugViews>()
            ))
            .Step<GpuWorld, WorldLights>(static made => made.Renderer)
            .Step<DrawInputs, GBuffer>(
                static made => made.Renderer,
                static inputs => new(inputs.Get<RenderView>(), inputs.Get<GpuWorld>(), inputs.Get<DrawLists>())
            )
            .Step<LightInputs, Picture>(
                static made => made.Renderer,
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
            .Step(
                static made => made.Culling,
                static inputs =>
                    new(
                        inputs.Get<RenderView>(),
                        inputs.Get<GpuWorld>(),
                        inputs.Find<CasterViews>(),
                        inputs.Find<MeshLods>(),
                        inputs.Find<AuxiliaryViews>(),
                        inputs.Find<MeshProxies>()
                    )
            )
            .Importer(static made => made.Importer);
    }
}
