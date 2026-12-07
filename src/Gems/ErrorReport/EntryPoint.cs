using Magic.Assets;
using Magic.CommandLine;
using Magic.Debugging;
using Magic.Events;
using Magic.Files;
using Magic.Graphics;
using Magic.Input;
using Magic.Platform;
using Magic.Projects;
using Magic.Utils;
using Magic.Worlds;

namespace Magic.ErrorReport;

/// <summary>
/// The gem: it makes the <see cref="ErrorReportWriter"/> that writes the error reports and the report window that its
/// key opens, and adds the console command <c>report [note]</c>.
/// </summary>
/// <remarks>
/// When the gem ends, a capture or a write that still runs stops.
/// </remarks>
public sealed class EntryPoint : Disposable, IGem
{
    private readonly ReportWindow _window;

    private readonly CancellationTokenSource _cancel = new();

    public EntryPoint(
        ErrorReportSettings settings,
        App app,
        World world,
        AssetManager assets,
        SettingsManager settingsManager,
        IFileSystem files,
        EventCoordinator events,
        DebugViews debugViews,
        IDebugUI? ui = null,
        IInput? input = null,
        IPlatform? platform = null
    )
    {
        Settings = settings;
        ErrorReportWriter = new ErrorReportWriter(
            settings,
            app,
            world,
            assets,
            settingsManager,
            files,
            events,
            debugViews,
            platform
        );
        _window = new ReportWindow(settings, ErrorReportWriter, world, ui, input, _cancel.Token);
        Track(() =>
        {
            _cancel.Cancel();
            _cancel.Dispose();
        });
    }

    /// <summary>
    /// The key, the folder and what a report holds. Game thread.
    /// </summary>
    public ErrorReportSettings Settings { get; }

    /// <summary>
    /// Takes what a report holds and writes it as a zip.
    /// </summary>
    public ErrorReportWriter ErrorReportWriter { get; }

    public void Update(in Frame frame)
    {
        ErrorReportWriter.Update();
        _window.Update();
    }

    [ConsoleCommand("report", "Writes an error report zip with screenshots, the log, the state and a note")]
    public async Task ReportAsync([Argument("A note on what went wrong; none when left out")] string[] note)
    {
        // Taken once: the gem disposes its source when it ends, and the token outlives it.
        CancellationToken cancel = _cancel.Token;
        ReportContents contents = await ErrorReportWriter.CaptureAsync(cancel).ConfigureAwait(false);
        await ErrorReportWriter.WriteAsync(contents, string.Join(' ', note), cancel).ConfigureAwait(false);
    }
}
