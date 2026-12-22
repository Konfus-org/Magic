using Magic.DeferredRendering;
using Magic.Graphics.Output;
using Magic.Graphics.Steps;
using Magic.Graphics.Views;
using Magic.Media;
using Magic.Projects;

namespace Magic.TemporalAntiAliasing;

public static class Gem
{
    public static void Register(GemBuilder gem) =>
        gem.EntryPoint(static services => new Renderer(services.Get<Assets>()))
            .Step<JitterInputs, TemporalJitter>(static made => made, static inputs => new(inputs.Get<RenderViews>()))
            .Step<TaaInputs, Picture>(
                static made => made,
                static inputs => new(inputs.Get<GBuffer>(), inputs.Get<Picture>(), inputs.Get<RenderViews>())
            );
}
