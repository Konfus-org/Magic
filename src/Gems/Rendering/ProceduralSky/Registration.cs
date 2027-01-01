using Magic.DeferredRendering;
using Magic.Ecs;
using Magic.Gem;
using Magic.Graphics.Worlds;
using Magic.Media;

namespace Magic.ProceduralSky;

public static class Registration
{
    public static void Register(GemRegistration gem) =>
        gem.Provides(static services => new SkyState(services.Get<IEcs>()))
            .Settings(static services => services.Get<SkyState>(), JsonTypes.Default.SkyState, "Rendering.Sky")
            .Provides(static services => new Renderer(services.Get<Assets>()))
            .Render<Renderer, GpuWorld, EnvironmentLight>(static part => part.RenderSkyLight)
            .Render<Renderer, SkyDrawInputs>(
                static part => part.RenderSky,
                static inputs => new(inputs.Get<GBuffer>(), inputs.Get<GpuWorld>())
            );
}
