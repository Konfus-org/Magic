using Magic.DeferredRendering;
using Magic.DeferredRendering.Culling;
using Magic.Graphics.Worlds;
using Magic.Media;
using Magic.Projects;

namespace Magic.Impostors;

public static class Registration
{
    public static void Register(GemDescription gem) =>
        gem.Settings(Contracts.Default.ImpostorsSettings, "Rendering.Impostors")
            .Provides(static services => new Renderer(services.Get<ImpostorsSettings>(), services.Get<Assets>()))
            .Render<Renderer, GpuWorld, MeshProxies>(static part => part.RenderAtlases)
            .Render<Renderer, ImpostorDrawInputs>(
                static part => part.RenderImpostors,
                static inputs =>
                    new(
                        inputs.Get<GBuffer>(),
                        inputs.Get<GpuWorld>(),
                        inputs.Get<DrawLists>(),
                        inputs.Get<MeshProxies>()
                    )
            );
}
