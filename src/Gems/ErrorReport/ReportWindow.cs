using System.Threading.Channels;
using Magic.Debugging;
using Magic.Input;
using Magic.Threading;

namespace Magic.ErrorReport;

/// <summary>
/// The report window: its key takes the screenshots first, then the window opens with a note and a Create button that
/// writes the report.
/// </summary>
/// <remarks>
/// Without a debug UI the key does nothing, and only the console command writes a report. Game thread.
/// </remarks>
public sealed class ReportWindow
{
    private readonly ErrorReportSettings _settings;

    private readonly Reporter _reporter;

    private readonly IDebugUI? _ui;

    private readonly IInput? _input;

    /// <summary>
    /// The capture that the key started, once it is done: the worker hands it to the game thread.
    /// </summary>
    private readonly Channel<Capture> _captured = Channel.CreateUnbounded<Capture>(
        new UnboundedChannelOptions { SingleReader = true }
    );

    /// <summary>
    /// Whether a capture that the key started still runs.
    /// </summary>
    private bool _isCapturing;

    /// <summary>
    /// The capture that the open window writes; null while the window is closed.
    /// </summary>
    private Capture? _shown;

    private string _note = string.Empty;

    /// <summary>
    /// Whether the note box takes the keys in the next frame, as it does when the window opens.
    /// </summary>
    private bool _isNoteFocused;

    internal ReportWindow(ErrorReportSettings settings, Reporter reporter, IDebugUI? ui, IInput? input)
    {
        _settings = settings;
        _reporter = reporter;
        _ui = ui;
        _input = input;
    }

    /// <summary>
    /// Starts a capture on the key, opens the window when the capture is done, and draws the window while it is open.
    /// </summary>
    internal void Update()
    {
        if (_ui is not { IsEnabled: true })
            return;

        if (!_isCapturing && _shown is null && _input is not null && _input[_settings.Key].WasPressed)
        {
            _isCapturing = true;
            CaptureAsync().FireAndForget();
        }

        if (_captured.Reader.TryRead(out Capture? captured))
        {
            _isCapturing = false;
            _shown = captured;
            _note = string.Empty;
            _isNoteFocused = true;
        }

        if (_shown is { } shown)
            Draw(_ui, shown);
    }

    /// <summary>
    /// Takes the capture, which starts on the game thread, and hands it to the game thread when its screenshots are
    /// written.
    /// </summary>
    private async Task CaptureAsync()
    {
        Capture capture = await _reporter.CaptureAsync(CancellationToken.None).ConfigureAwait(false);
        _captured.Writer.TryWrite(capture);
    }

    private void Draw(IDebugUI ui, Capture shown)
    {
        bool isOpen = true;
        ui.Begin("Error Report", ref isOpen);
        ui.Label($"Report: {shown.Name}.zip");
        ui.Input("Note", ref _note, "What went wrong", _isNoteFocused);
        _isNoteFocused = false;
        bool isCreated = ui.Button("Create");
        ui.End();

        if (isCreated)
        {
            _reporter.WriteAsync(shown, _note, CancellationToken.None).FireAndForget();
            _shown = null;
        }
        else if (!isOpen)
        {
            _reporter.Discard(shown);
            _shown = null;
        }
    }
}
