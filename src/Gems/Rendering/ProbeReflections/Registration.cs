using Magic.DeferredRendering;
using Magic.Ecs;
using Magic.Graphics.Output;
using Magic.Graphics.Views;
using Magic.Graphics.Worlds;
using Magic.Media;
using Magic.Projects;

namespace Magic.ProbeReflections;

public static class Registration
{
    public static void Register(GemDescription gem) =>
        gem.Settings(Contracts.Default.ProbeReflectionsSettings, "Rendering.Reflections")
            .Provides(static services => new Renderer(
                services.Get<ProbeReflectionsSettings>(),
                services.Get<Assets>(),
                services.Get<IEcs>()
            ))
            .DebugView(static _ => Renderer.FacesView)
            .LateUpdate(static services => services.Get<Renderer>().Publish)
            .Render<Renderer, GpuWorld, CaptureViews>(static part => part.RenderCaptures)
            .Render<Renderer, ProbeFaceInputs, Picture>(
                static part => part.RenderFace,
                static inputs => new(inputs.Get<RenderView>(), inputs.Get<Picture>())
            )
            .Render<Renderer, RenderView, ReflectionProbes>(static part => part.RenderProbes);
}
