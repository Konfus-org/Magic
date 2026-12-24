using Magic.DeferredRendering;
using Magic.DeferredRendering.Culling;
using Magic.Graphics.Views;
using Magic.Graphics.Worlds;
using Magic.Media;
using Magic.Projects;

namespace Magic.CascadedShadows;

public static class Registration
{
    public static void Register(GemDescription gem) =>
        gem.Settings(Contracts.Default.CascadedShadowsSettings, "Rendering.Shadows")
            .Provides(static services => new Renderer(services.Get<CascadedShadowsSettings>(), services.Get<Assets>()))
            .DebugView(static _ => Renderer.CascadesView)
            .DebugView(static _ => Renderer.SunVisibilityView)
            .Render<Renderer, CascadeInputs, CasterViews>(
                static part => part.RenderCascadeViews,
                static inputs => new(inputs.Get<RenderView>(), inputs.Get<GpuWorld>(), inputs.Find<MeshProxies>())
            )
            .Render<Renderer, CascadeDrawInputs, DrawnCascades>(
                static part => part.RenderCascades,
                static inputs => new(inputs.Get<GpuWorld>(), inputs.Get<DrawLists>())
            )
            .Render<Renderer, SunShadowInputs>(
                static part => part.RenderSunShadow,
                static inputs => new(inputs.Get<GBuffer>(), inputs.Get<GpuWorld>(), inputs.Find<DrawnCascades>())
            );
}
