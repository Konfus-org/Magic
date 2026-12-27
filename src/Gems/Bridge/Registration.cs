using Magic.CLI;
using Magic.Debugging;
using Magic.Gem;
using Magic.Graphics.Output;
using Magic.Graphics.Views;

namespace Magic.Bridge;

public static class Registration
{
    public static void Register(GemDescription gem) =>
        gem.Provides(static services => new Link(services.Get<App>(), services.Get<ITerminal>(), services.Get<Log>()))
            .Provides(static services => new Frames(services.Get<App>(), services.Get<Log>()))
            .Render<Frames, FrameInput>(
                static part => part.SendFrame,
                static inputs => new(inputs.Get<RenderView>(), inputs.Get<Picture>())
            );
}
