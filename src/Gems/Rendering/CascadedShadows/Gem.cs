using Magic.DeferredRendering;
using Magic.DeferredRendering.Culling;
using Magic.Graphics.Output;
using Magic.Graphics.Views;
using Magic.Graphics.Worlds;
using Magic.Media;
using Magic.Projects;

namespace Magic.CascadedShadows;

public static class Gem
{
    public static void Register(GemBuilder gem)
    {
        gem.Json(CascadedShadowsJson.Default);
        gem.Settings(CascadedShadowsJson.Default.CascadedShadowsSettings);
        gem.EntryPoint(static services => new EntryPoint(
                services.Get<CascadedShadowsSettings>(),
                services.Get<Assets>(),
                services.Get<DebugViews>()
            ))
            .Step<CascadeInputs, CasterViews>(
                static made => made.Renderer,
                static inputs => new(inputs.Get<RenderView>(), inputs.Get<GpuWorld>(), inputs.Find<MeshProxies>())
            )
            .Step<CascadeDrawInputs, DrawnCascades>(
                static made => made.Renderer,
                static inputs => new(inputs.Get<GpuWorld>(), inputs.Get<DrawLists>())
            )
            .StepFrom(
                static made => made.Renderer,
                static inputs => new(inputs.Get<GBuffer>(), inputs.Get<GpuWorld>(), inputs.Find<DrawnCascades>())
            );
    }
}
