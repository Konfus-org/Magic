using Magic.DeferredRendering;
using Magic.Graphics.Output;
using Magic.Media;
using Magic.Projects;

namespace Magic.AmbientOcclusion;

public static class Registration
{
    public static void Register(GemDescription gem) =>
        gem.Provides(static services => new Renderer(services.Get<Assets>(), services.Get<DebugViews>()))
            .Render<Renderer, GBuffer>(static part => part.RenderOcclusion);
}
