using Magic.DeferredRendering;
using Magic.Ecs;
using Magic.Graphics.Output;
using Magic.Graphics.Views;
using Magic.Graphics.Worlds;
using Magic.Media;
using Magic.Projects;

namespace Magic.ProbeReflections;

public static class Gem
{
    public static void Register(GemBuilder gem) =>
        gem.EntryPoint(static services => new EntryPoint(
                services.Get<Assets>(),
                services.Get<IEcs>(),
                services.Get<DebugViews>()
            ))
            .Step<GpuWorld, CaptureViews>(static made => made.Renderer)
            .Step<ProbeFaceInputs, Picture>(
                static made => made.Renderer,
                static inputs => new(inputs.Get<RenderView>(), inputs.Get<Picture>())
            )
            .Step<RenderView, ReflectionProbes>(static made => made.Renderer);
}
