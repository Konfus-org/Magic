using Magic.DeferredRendering;
using Magic.DeferredRendering.Culling;
using Magic.Graphics.Worlds;
using Magic.Media;
using Magic.Projects;

namespace Magic.Impostors;

public static class Gem
{
    public static void Register(GemBuilder gem) =>
        gem.EntryPoint(static services => new Renderer(services.Get<Assets>()))
            .Step(static made => made)
            .StepFrom(
                static made => made,
                static inputs =>
                    new(
                        inputs.Get<GBuffer>(),
                        inputs.Get<GpuWorld>(),
                        inputs.Get<DrawLists>(),
                        inputs.Get<MeshProxies>()
                    )
            );
}
