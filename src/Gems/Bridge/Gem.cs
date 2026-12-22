using Magic.CommandLine;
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
public static class Gem
{
    public static void Register(GemBuilder gem) =>
        gem.EntryPoint(static services => new EntryPoint(
                services.Get<App>(),
                services.Get<ITerminal>(),
                services.Get<IConsole>()
            ))
            .LogSink(static made => made.Link)
            .StepFrom(
                static made => made.Frames,
                static inputs => new FrameInput(inputs.Get<RenderView>(), inputs.Get<Picture>())
            );
}
