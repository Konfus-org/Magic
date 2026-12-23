using Magic.DeferredRendering;
using Magic.DeferredRendering.Culling;
using Magic.Graphics.Worlds;
using Magic.Media;
using Magic.Projects;

namespace Magic.Impostors;

public static class Registration
{
    public static void Register(GemDescription gem) =>
        gem.Provides(static services => new Renderer(services.Get<Assets>()))
            .Render<Renderer, GpuWorld, MeshProxies>()
            .Render<Renderer, ImpostorDrawInputs>(static inputs =>
                new(inputs.Get<GBuffer>(), inputs.Get<GpuWorld>(), inputs.Get<DrawLists>(), inputs.Get<MeshProxies>())
            );
}
