using Magic.CommandLine;
using Magic.Debugging;
using Magic.Graphics.Output;
using Magic.Graphics.Views;
using Magic.Projects;

namespace Magic.Bridge;

/// <summary>
/// The gem that lets an editor host Magic, as Wizard's engine protocol v1 says: JSON-RPC on the standard input and
/// output, the log as notifications, and the frames on a named pipe.
/// </summary>
/// <remarks>
/// It speaks only when an owner holds the input and the output (<c>--owner</c>). Without one, it does nothing.
/// </remarks>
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
