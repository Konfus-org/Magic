using Magic.DeferredRendering.Culling;
using Magic.Graphics.Gpu;
using Magic.Graphics.Worlds;
using Magic.Media;
using Magic.Projects;

namespace Magic.LevelsOfDetail;

public static class Registration
{
    public static void Register(GemDescription gem) =>
        gem.Provides(static _ => new LevelsGenerator())
            .Provides(static services => new Renderer(services.Get<Assets>()))
            .Provides<IExtraGeometry>(static services => services.Get<Renderer>())
            .Render<Renderer, GpuWorld, MeshLods>(static part => part.RenderLods);
}
