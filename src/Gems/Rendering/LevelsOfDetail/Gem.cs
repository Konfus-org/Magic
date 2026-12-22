using Magic.Graphics.Gpu;
using Magic.Media;
using Magic.Projects;

namespace Magic.LevelsOfDetail;

public static class Gem
{
    public static void Register(GemBuilder gem) =>
        gem.EntryPoint(static services => new Renderer(services.Get<Assets>()))
            .Step(static made => made)
            .Provides<IExtraGeometry>(static made => made);
}
