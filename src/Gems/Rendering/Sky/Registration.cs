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
            .Settings(static services => services.Get<SkyState>(), Contracts.Default.SkyState, new("Sky"))
            .Provides(static services => new Renderer(services.Get<Assets>()))
            .Render<GpuWorld, EnvironmentLight>(static services => services.Get<Renderer>())
            .Render<SkyDrawInputs>(
                static services => services.Get<Renderer>(),
                static inputs => new(inputs.Get<GBuffer>(), inputs.Get<GpuWorld>())
            );
}
