using System.CommandLine;
using Magic.Debugging;
using Magic.Events;
using Magic.Files;
using Magic.Graphics.Output;
using Magic.Input;
using Magic.Media;
using Magic.Platform;
using Magic.Projects;
using Magic.Utils;
using Magic.Worlds;

namespace Magic.ErrorReport;

/// <summary>
/// The gem: it makes the <see cref="ErrorReportWriter"/> that writes the error reports and the report window that its
/// key opens, and adds the console command <c>report [summary]</c>.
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
        Assets assets,
        Settings allSettings,
        IFileSystem files,
        EventCoordinator events,
        DebugViews debugViews,
        IDebugUI? ui,
        IInput? input,
        IPlatform? platform
    )
    {
        ErrorReportWriter = new ErrorReportWriter(
            settings,
            app,
            world,
            assets,
            allSettings,
            files,
            events,
            debugViews,
            platform
        );
        _window = new ReportWindow(settings, ErrorReportWriter, app, world, ui, input, _cancel.Token);
        Track(() =>
        {
            _cancel.Cancel();
            _window.End();
            _cancel.Dispose();
        });
    }

    /// <summary>
    /// Takes what a report holds and writes it as a zip.
    /// </summary>
    public ErrorReportWriter ErrorReportWriter { get; }

    public void Update(in Frame frame)
    {
        ErrorReportWriter.Update();
        _window.Update();
    }

    /// <summary>
    /// <c>report</c>, which runs <see cref="ReportAsync"/>.
    /// </summary>
    internal Command Create()
    {
        Argument<string[]> summary = new("summary")
        {
            Description =
                "What went wrong, in one line; when left out, the report window asks for a summary and a description",
            Arity = ArgumentArity.ZeroOrMore,
            DefaultValueFactory = _ => [],
        };
        Command command = new(
            "report",
            "Writes an error report zip with screenshots, the log, the state and what is wrong"
        )
        {
            summary,
        };
        command.SetAction((parsed, cancel) => ReportAsync(parsed.GetRequiredValue(summary)));

        return command;
    }

    private Task ReportAsync(string[] summary) =>
        _window.OpenAsync(summary.Length > 0 ? string.Join(' ', summary) : null);
}
