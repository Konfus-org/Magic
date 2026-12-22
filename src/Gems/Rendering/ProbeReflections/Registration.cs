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
        gem.Provides(static services => new Renderer(services.Get<Assets>(), services.Get<IEcs>()))
            .DebugView(static _ => Renderer.FacesView)
            .LateUpdate(static services => services.Get<Renderer>().Publish)
            .Render<GpuWorld, CaptureViews>(static services => services.Get<Renderer>())
            .Render<ProbeFaceInputs, Picture>(
                static services => services.Get<Renderer>(),
                static inputs => new(inputs.Get<RenderView>(), inputs.Get<Picture>())
            )
            .Render<RenderView, ReflectionProbes>(static services => services.Get<Renderer>());
}
