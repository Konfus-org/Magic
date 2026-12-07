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
/// Without a debug UI, or while it is hidden, the key does nothing, and only the console command writes a report. Game
/// thread.
/// </remarks>
internal sealed class ReportWindow(
    ErrorReportSettings settings,
    ErrorReportWriter writer,
    World world,
    IDebugUI? ui,
    IInput? input,
    CancellationToken cancel
)
{
    /// <summary>
    /// The capture that the key started, from the key until the window closes; null while the window is closed.
    /// </summary>
    private Task? _capturing;

    /// <summary>
    /// What the capture took, which it writes before its task completes; null until then.
    /// </summary>
    private volatile ReportContents? _captured;

    private string _note = string.Empty;

    /// <summary>
    /// Whether the world was paused before the key paused it, which it goes back to when the window closes.
    /// </summary>
    private bool _wasPaused;

    /// <summary>
    /// Starts a capture on the key, and draws the window once the capture is done.
    /// </summary>
    public void Update()
    {
        if (ui is null)
            return;

        if (_capturing is null)
        {
            if (input is null || !ui.IsEnabled || !input[settings.Key].WasPressed)
                return;

            // The capture reads the state of the run before it first waits, so the report holds the world as it ran.
            _capturing = CaptureAsync();
            _wasPaused = world.IsPaused;
            world.IsPaused = true;
            _note = string.Empty;
        }

        if (!_capturing.IsCompleted)
            return;

        if (_captured is { } shown)
            Draw(ui, shown);
        else
        {
            // A capture that failed opens no window, so the world runs again as it did.
            if (_capturing.Exception is { } fault)
                Log.Error($"The error report was not captured: {fault.InnerException ?? fault}");

            Close();
        }
    }

    private async Task CaptureAsync() => _captured = await writer.CaptureAsync(cancel).ConfigureAwait(false);

    private void Draw(IDebugUI ui, ReportContents shown)
    {
        bool isOpen = true;
        ui.BeginWindow("Error Report", ref isOpen);
        ui.Label($"Report: {shown.Name}.zip");
        ui.Input("Note", ref _note, "What went wrong", focus: true);
        bool isCreated = ui.Button("Create");
        ui.EndWindow();

        if (isCreated)
        {
            writer.WriteAsync(shown, _note, cancel).FireAndForget();
            Close();
        }
        else if (!isOpen)
        {
            writer.Discard(shown);
            Close();
        }
    }

    private void Close()
    {
        _capturing = null;
        _captured = null;
        world.IsPaused = _wasPaused;
    }
}
