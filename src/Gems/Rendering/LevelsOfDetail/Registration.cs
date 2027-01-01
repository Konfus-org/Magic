using Magic.Debugging;
using Magic.DeferredRendering.Culling;
using Magic.Gem;
using Magic.Graphics.Gpu;
using Magic.Graphics.Worlds;
using Magic.Media;

namespace Magic.LevelsOfDetail;

public static class Registration
{
    public static void Register(GemRegistration gem) =>
        gem.Provides(static services => new LevelsGenerator(services.Get<Log>()))
            .Provides(static services => new Renderer(services.Get<Assets>(), services.Get<Log>()))
            .Provides<IExtraGeometry>(static services => services.Get<Renderer>())
            .Render<Renderer, GpuWorld, MeshLevels>(static part => part.RenderMeshLevels);
}
