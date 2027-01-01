using Magic.DeferredRendering;
using Magic.DeferredRendering.Culling;
using Magic.Gem;
using Magic.Graphics.Worlds;
using Magic.Media;

namespace Magic.Impostors;

public static class Registration
{
    public static void Register(GemRegistration gem) =>
        gem.Settings(JsonTypes.Default.ImpostorsSettings, "Rendering.Impostors")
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
