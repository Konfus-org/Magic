using Magic.Assets;
using Magic.CommandLine;
using Magic.Configuration;
using Magic.Debugging;
using Magic.Events;
using Magic.Files;
using Magic.Graphics;
using Magic.Input;
using Magic.Projects;
using Magic.Worlds;

namespace Magic.ErrorReport;

/// <summary>
/// The gem: it makes the <see cref="Reporter"/> that writes the error reports and the <see cref="ReportWindow"/> that
/// its key opens, and adds the console command <c>report [note]</c>.
/// </summary>
public sealed class EntryPoint : IGem
{
    public EntryPoint(
        ErrorReportSettings settings,
        App app,
        World world,
        AssetManager assets,
        Settings allSettings,
        IRuntimeStateReader states,
        IFileSystem files,
        EventCoordinator events,
        DebugViews debugViews,
        IDebugUI? ui = null,
        IInput? input = null
    )
    {
        Settings = settings;
        Reporter = new Reporter(settings, app, world, assets, allSettings, states, files, events, debugViews);
        Window = new ReportWindow(settings, Reporter, world, ui, input);
    }

    /// <summary>
    /// The key, the folder and what a report holds. Game thread.
    /// </summary>
    public ErrorReportSettings Settings { get; }

    /// <summary>
    /// Takes what a report holds and writes it as a zip.
    /// </summary>
    public Reporter Reporter { get; }

    /// <summary>
    /// The window that the key opens, with the note and the Create button. Game thread.
    /// </summary>
    public ReportWindow Window { get; }

    public void Update(in Frame frame)
    {
        Reporter.Update();
        Window.Update();
    }

    [ConsoleCommand("report", "Writes an error report zip with screenshots, the log, the state and a note")]
    public async Task ReportAsync([Argument("A note on what went wrong; none when left out")] string[] note)
    {
        Capture capture = await Reporter.CaptureAsync(CancellationToken.None).ConfigureAwait(false);
        await Reporter.WriteAsync(capture, string.Join(' ', note), CancellationToken.None).ConfigureAwait(false);
    }
}
