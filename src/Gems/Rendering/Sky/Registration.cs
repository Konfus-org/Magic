using Magic.DeferredRendering;
using Magic.Ecs;
using Magic.Graphics.Worlds;
using Magic.Media;
using Magic.Projects;

namespace Magic.Sky;

public static class Registration
{
    public static void Register(GemDescription gem) =>
        gem.Provides(static services => new SkyState(services.Get<IEcs>()))
            .Settings(static services => services.Get<SkyState>(), Contracts.Default.SkyState, "Sky")
            .Provides(static services => new Renderer(services.Get<Assets>()))
            .Render<Renderer, GpuWorld, EnvironmentLight>()
            .Render<Renderer, SkyDrawInputs>(static inputs => new(inputs.Get<GBuffer>(), inputs.Get<GpuWorld>()));
}
