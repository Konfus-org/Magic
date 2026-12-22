using Magic.DeferredRendering;
using Magic.Ecs;
using Magic.Graphics.Worlds;
using Magic.Media;
using Magic.Projects;

namespace Magic.Sky;

public static class Gem
{
    public static void Register(GemBuilder gem)
    {
        gem.Json(SkyJson.Default);
        gem.EntryPoint(static services => new EntryPoint(services.Get<Assets>(), services.Get<IEcs>()))
            .Settings(static made => made.State, SkyJson.Default.SkyState, new("Sky"))
            .Step(static made => made.Renderer)
            .StepFrom(
                static made => made.Renderer,
                static inputs => new(inputs.Get<GBuffer>(), inputs.Get<GpuWorld>())
            );
    }
}
