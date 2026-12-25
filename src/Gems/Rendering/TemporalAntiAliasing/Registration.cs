using Magic.DeferredRendering;
using Magic.Graphics.Output;
using Magic.Graphics.Steps;
using Magic.Graphics.Views;
using Magic.Media;
using Magic.Projects;

namespace Magic.TemporalAntiAliasing;

public static class Registration
{
    public static void Register(GemDescription gem) =>
        gem.Provides(static services => new Renderer(services.Get<Assets>()))
            .Render<Renderer, RenderViews, TemporalJitter>(static _ => Renderer.RenderJitter)
            .Render<Renderer, TaaInputs, Picture>(
                static part => part.RenderResolve,
                static inputs => new(inputs.Get<GBuffer>(), inputs.Get<Picture>(), inputs.Get<RenderViews>())
            );
}
