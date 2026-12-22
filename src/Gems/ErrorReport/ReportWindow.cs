using System.CommandLine;
using Magic.Debugging;
using Magic.Input;
using Magic.Threading;
using Magic.Utils;
using Magic.Worlds;

namespace Magic.ErrorReport;

/// <summary>
/// The steps of a report: the report window asks what is wrong, then the capture runs with the world paused and all
/// input blocked, under a notice in the middle of the screen. The zip is then written in the background, and the world
/// runs again as before.
/// </summary>
/// <remarks>
/// The key opens the window while the debug UI shows. Without a debug UI, or with a summary already given, the capture
/// starts at once. Magic does not close from the start of the capture until the zip is written. Game thread.
/// </remarks>
internal sealed class ReportWindow(
    ErrorReportSettings settings,
    ErrorReportWriter writer,
    App app,
    World world,
    IDebugUI? ui,
    IInput? input
) : Disposable
{
    private const string WaitNotice = "Please wait, capturing bug...";

    private readonly CancellationTokenSource _cancel = new();

    private Step _step;

    /// <summary>
    /// The report of the open window: the write's task once the capture starts, or a completed task when the window
    /// closes with no report.
    /// </summary>
    private TaskCompletionSource<Task> _report = new();

    /// <summary>
    /// The capture, from its start until it ends; null at other times.
    /// </summary>
    private Task<Result<ReportContents>>? _capture;

    /// <summary>
    /// What is wrong, in one line.
    /// </summary>
    private string _summary = string.Empty;

    /// <summary>
    /// What happened, in as many lines as the user needs.
    /// </summary>
    private string _description = string.Empty;

    /// <summary>
    /// Whether the world was paused before the report paused it, which it goes back to when the capture ends.
    /// </summary>
    private bool _wasPaused;

    /// <summary>
    /// Starts a report: it asks for a summary and a description when <paramref name="summary"/> is null and the debug
    /// UI shows, else it captures at once with that summary. Completes when the zip is written, or when the window
    /// closes with no report.
    /// </summary>
    public Task OpenAsync(string? summary)
    {
        if (_step != Step.Closed)
        {
            Log.Warn("An error report is open already.", onScreen: true);

            return Task.CompletedTask;
        }

        _report = new TaskCompletionSource<Task>(TaskCreationOptions.RunContinuationsAsynchronously);
        _wasPaused = world.IsPaused;
        world.IsPaused = true;
        _summary = summary ?? string.Empty;
        _description = string.Empty;
        if (summary is null && ui is { IsEnabled: true })
            _step = Step.Asking;
        else
            StartCapture();

        return _report.Task.Unwrap();
    }

    /// <summary>
    /// Opens the window on the key, draws it while it asks, and shows the notice while the capture runs.
    /// </summary>
    public void Update()
    {
        if (_step == Step.Closed && ui is { IsEnabled: true } && input is not null && input[settings.Key].WasPressed)
            OpenAsync(null).FireAndForget();

        if (_step == Step.Asking && ui is not null)
            Ask(ui);

        if (_step != Step.Capturing)
            return;

        if (_capture is { IsCompleted: false })
        {
            ui?.Notice(WaitNotice);

            return;
        }

        // The write goes on in the background: it needs no frames.
        Close();
    }

    /// <summary>
    /// Ends a report that the gem's end cuts off: the input and the world go back as they were.
    /// </summary>
    public void End()
    {
        if (_step == Step.Closed)
            return;

        _report.TrySetCanceled(_cancel.Token);
        Close();
    }

    /// <summary>
    /// <c>report</c>, which starts a report with the summary that the line gives.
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
        command.SetAction(
            (parsed, cancel) =>
            {
                string[] words = parsed.GetRequiredValue(summary);

                return OpenAsync(words.Length > 0 ? string.Join(' ', words) : null);
            }
        );

        return command;
    }

    protected override void OnDispose()
    {
        _cancel.Cancel();
        End();
        _cancel.Dispose();
    }

    private void Ask(IDebugUI shown)
    {
        bool isOpen = true;
        // A window that the user sizes, in the middle of the screen, with the description as high as the window lets it
        // be.
        shown.BeginWindow("Error Report", ref isOpen, scrollable: true, WindowPosition.Center);
        shown.Input("Summary", ref _summary, "What is wrong, in one line", focus: true);
        shown.TextArea("Description", ref _description, lines: 0);
        bool isCreated = shown.Button("Create");
        shown.EndWindow();

        if (isCreated)
            StartCapture();
        else if (!isOpen)
        {
            _report.SetResult(Task.CompletedTask);
            Close();
        }
    }

    private void StartCapture()
    {
        _step = Step.Capturing;
        input?.IsBlocked = true;
        _report.SetResult(CaptureAndWriteAsync($"Summary: {_summary}\n\nDescription:\n{_description}\n"));
    }

    /// <summary>
    /// Captures the report and writes its zip, and Magic does not close until both are done. Starts on the game thread,
    /// which the capture reads the state on.
    /// </summary>
    private async Task CaptureAndWriteAsync(string note)
    {
        // The capture and the zip take a few seconds. A minute also lets a few screenshots wait their 15 s and fail,
        // and a close does not wait longer than a user does.
        using MustFinish finish = new(app, "the error report", TimeSpan.FromMinutes(1));
        _capture = writer.CaptureAsync(_cancel.Token);
        Result<ReportContents> captured = await _capture.ConfigureAwait(false);
        if (!captured.Ok)
        {
            Log.Error($"The error report was not captured: {captured.Error}", onScreen: true);

            return;
        }

        await writer.WriteAsync(captured.Value, note, _cancel.Token).ConfigureAwait(false);
    }

    private void Close()
    {
        _step = Step.Closed;
        _capture = null;
        input?.IsBlocked = false;
        world.IsPaused = _wasPaused;
    }

    private enum Step
    {
        Closed,
        Asking,
        Capturing,
    }
}
