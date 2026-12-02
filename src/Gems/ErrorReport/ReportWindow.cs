using System.Threading.Channels;
using Magic.Debugging;
using Magic.Input;
using Magic.Threading;
using Magic.Worlds;

namespace Magic.ErrorReport;

/// <summary>
/// The report window: its key takes the screenshots first and pauses the world, then the window opens with a note and
/// a Create button that writes the report. The world runs again as before when the window closes.
/// </summary>
/// <remarks>
/// Without a debug UI the key does nothing, and only the console command writes a report. Game thread.
/// </remarks>
public sealed class ReportWindow
{
    private readonly ErrorReportSettings _settings;

    private readonly Reporter _reporter;

    private readonly World _world;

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

    /// <summary>
    /// Whether the world was paused before the key paused it, which it goes back to when the window closes.
    /// </summary>
    private bool _wasPaused;

    /// <summary>
    /// Whether the capture in work threw. The capture's thread sets it, and the game thread reads it.
    /// </summary>
    private volatile bool _hasCaptureFailed;

    internal ReportWindow(ErrorReportSettings settings, Reporter reporter, World world, IDebugUI? ui, IInput? input)
    {
        _settings = settings;
        _reporter = reporter;
        _world = world;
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
            // The capture reads the state of the run before it first waits, so the report holds the world as it ran.
            CaptureAsync().FireAndForget();
            _wasPaused = _world.IsPaused;
            _world.IsPaused = true;
        }

        // A capture that failed opens no window, so the world runs again as it did.
        if (_hasCaptureFailed)
        {
            _hasCaptureFailed = false;
            _isCapturing = false;
            _world.IsPaused = _wasPaused;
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
        try
        {
            Capture capture = await _reporter.CaptureAsync(CancellationToken.None).ConfigureAwait(false);
            _captured.Writer.TryWrite(capture);
        }
        catch
        {
            _hasCaptureFailed = true;

            throw;
        }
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
            _world.IsPaused = _wasPaused;
        }
        else if (!isOpen)
        {
            _reporter.Discard(shown);
            _shown = null;
            _world.IsPaused = _wasPaused;
        }
    }
}
