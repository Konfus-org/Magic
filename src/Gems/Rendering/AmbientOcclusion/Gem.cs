using Magic.Graphics.Output;
using Magic.Media;
using Magic.Projects;

namespace Magic.AmbientOcclusion;

public static class Gem
{
    public static void Register(GemBuilder gem) =>
        gem.EntryPoint(static services => new Renderer(services.Get<Assets>(), services.Get<DebugViews>()))
            .StepFrom(static made => made);
}
