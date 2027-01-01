using Magic.DeferredRendering;
using Magic.Gem;
using Magic.Graphics.Features;
using Magic.Graphics.Output;
using Magic.Graphics.Views;
using Magic.Media;

namespace Magic.TemporalAntiAliasing;

public static class Registration
{
    public static void Register(GemRegistration gem) =>
        gem.Provides(static services => new Renderer(services.Get<Assets>()))
            .Render<Renderer, RenderViews, TemporalJitter>(static _ => Renderer.RenderJitter)
            .Render<Renderer, TaaInputs, Picture>(
                static part => part.RenderResolve,
                static inputs => new(inputs.Get<GBuffer>(), inputs.Get<Picture>(), inputs.Get<RenderViews>())
            );
}
