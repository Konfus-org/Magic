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
public sealed class EntryPoint(App app, IFileSystem files, IWindow? window = null) : IGem
{
    /// <summary>
    /// The captures of the RenderDoc that started Magic. Game thread.
    /// </summary>
    /// <remarks>
    /// A headless run has the platform's window part too, but no window of the app: it presents no frame.
    /// </remarks>
    public Captures Captures { get; } = new(files, window is not null && app.Window is not null);

    public void Update(in Frame frame) => Captures.LogWritten();
}
