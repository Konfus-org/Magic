using Magic.DeferredRendering;
using Magic.DeferredRendering.Culling;
using Magic.Gem;
using Magic.Graphics.Output;
using Magic.Graphics.Views;
using Magic.Graphics.Worlds;
using Magic.Media;

namespace Magic.CascadedShadows;

public static class Registration
{
    public static void Register(GemRegistration gem) =>
        gem.Settings(JsonTypes.Default.CascadedShadowsSettings, "Rendering.Shadows")
            .Provides(static services => new Renderer(services.Get<CascadedShadowsSettings>(), services.Get<Assets>()))
            .DebugView(static _ => Renderer.CascadesView)
            .DebugView(static _ => new SurfaceDebugView(
                "CascadedShadows",
                "SunVisibility",
                "The part of the sun's or the moon's light that its shadow map leaves at each surface, from 0 to 1.",
                SurfaceDebugView.DirectionalVisibility,
                OutputMode.RawValue
            ))
            .Render<Renderer, CascadeViewInputs, CasterViews>(
                static part => part.RenderCascadeViews,
                static inputs => new(inputs.Get<RenderView>(), inputs.Get<GpuWorld>(), inputs.Find<MeshProxies>())
            )
            .Render<Renderer, CascadeDrawInputs, DrawnCascades>(
                static part => part.RenderCascades,
                static inputs => new(inputs.Get<GpuWorld>(), inputs.Get<DrawLists>())
            )
            .Render<Renderer, SunShadowSurfaceInputs>(
                static part => part.RenderSunShadows,
                static inputs => new(inputs.Get<GBuffer>(), inputs.Get<GpuWorld>(), inputs.Find<DrawnCascades>())
            );
}
