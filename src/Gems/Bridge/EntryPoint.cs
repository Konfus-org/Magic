using Magic.CommandLine;
using Magic.Utils;

namespace Magic.Bridge;

/// <summary>
/// The gem's object: the link to the owner, and the frames that it sends.
/// </summary>
public sealed class EntryPoint : Disposable
{
    internal EntryPoint(App app, ITerminal terminal, IConsole console)
    {
        Link = new Link(app, terminal, console);
        Track(Link);
        Frames = new Frames(Link);
        Track(Frames);
        Link.Start();
    }

    internal Link Link { get; }

    internal Frames Frames { get; }
}
