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
            .Render<JitterInputs, TemporalJitter>(
                static services => services.Get<Renderer>(),
                static inputs => new(inputs.Get<RenderViews>())
            )
            .Render<TaaInputs, Picture>(
                static services => services.Get<Renderer>(),
                static inputs => new(inputs.Get<GBuffer>(), inputs.Get<Picture>(), inputs.Get<RenderViews>())
            );
}
