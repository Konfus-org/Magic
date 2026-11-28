using System.CommandLine;
using Magic.CommandLine;
using Magic.Files;
using Magic.Platform;
using Magic.Projects;

namespace Magic.RenderDoc;

/// <summary>
/// The gem: it makes its <see cref="Captures"/> and adds the console command <c>render-doc</c>, which captures the next
/// frames with RenderDoc into <c>Captures/</c> beside Magic.
/// </summary>
/// <remarks>
/// It captures only when RenderDoc started Magic, on Windows, in a run with a window: Magic never loads RenderDoc
/// itself.
/// </remarks>
public sealed class EntryPoint : IGem
{
    public EntryPoint(App app, ConsoleCommands commands, IFileSystem files, IWindow? window = null)
    {
        // A headless run has the platform's window part too, but no window of the app: it presents no frame.
        Captures = new(files, window is not null && app.Window is not null);
        Option<int> frames = new("--frames")
        {
            Description = "How many frames in a row the capture holds",
            DefaultValueFactory = _ => 1,
        };
        Command renderDoc = new(
            "render-doc",
            "Captures the next frames with RenderDoc, when RenderDoc started Magic, into Captures/ beside Magic"
        )
        {
            frames,
        };
        renderDoc.SetAction(parsed => Captures.Capture(parsed.GetValue(frames)));
        commands.Register(renderDoc);
    }

    /// <summary>
    /// The captures of the RenderDoc that started Magic. Game thread.
    /// </summary>
    public Captures Captures { get; }

    public void Update(in Frame frame) => Captures.LogWritten();
}
