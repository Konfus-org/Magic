using Magic.Graphics.Gpu;
using Magic.Media;
using Magic.Projects;

namespace Magic.LevelsOfDetail;

public static class Registration
{
    public static void Register(GemDescription gem) =>
        gem.Provides(static _ => new LevelsGenerator())
            .Provides(static services => new Renderer(services.Get<Assets>()))
            .Provides<IExtraGeometry>(static services => services.Get<Renderer>())
            .Render(static services => services.Get<Renderer>());
}
