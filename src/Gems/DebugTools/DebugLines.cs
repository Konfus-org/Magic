using System.Diagnostics;
using Magic.Debugging;
using Magic.Graphics.Output;
using Magic.Input;
using Magic.Utils;
using Magic.Worlds;

namespace Magic.DebugTools;

/// <summary>
/// Shows the debug lines with the debug UI: the frame rate and the memory, the debug view that shows, and what a load
/// of the world does.
/// </summary>
/// <remarks>
/// The key of <see cref="DebugToolsSettings.FrameRateKey"/> shows and hides the line of the frame rate. Without input, no
/// key works. It listens to the meters only while that line shows, and reads them each <see cref="CollectSec"/>.
/// </remarks>
internal sealed class DebugLines(
    DebugToolsSettings settings,
    IDebugUI ui,
    World world,
    DebugViews debugViews,
    Metrics metrics,
    IInput? input
) : Disposable
{
    // Seconds between two reads of the meters.
    private const double CollectSec = 0.5;

    // What listens to the meters, while the line of the frame rate shows; null while it does not.
    private FrameMeter? _meter;

    private long _collectedTimestamp;

    private string _frameRateLine = string.Empty;

    // The key of the debug view that _debugViewLine names, so the line is made one time for each view.
    private string _debugView = DebugViews.Final;

    private string _debugViewLine = string.Empty;

    // The load whose step _loadingStepLine shows, so the line is made one time for each step.
    private LoadingText? _loading;

    private string _loadingStepLine = string.Empty;

    /// <summary>
    /// Has the debug UI show the lines from the next frame.
    /// </summary>
    /// <remarks>
    /// Call it after the debug UI took the lines of the frame: the lines are then the first of the next frame, so they
    /// show over each line that Core and the gems report in that frame. While the debug UI is hidden, the key does
    /// nothing and the meters are not read.
    /// </remarks>
    internal void Report()
    {
        if (ui.IsEnabled && input is not null && input[settings.FrameRateKey].WasPressed)
            settings.IsFrameRateShown = !settings.IsFrameRateShown;

        if (!ui.IsEnabled || !settings.IsFrameRateShown)
        {
            _meter?.Dispose();
            _meter = null;
            _frameRateLine = string.Empty;
        }
        else if (_meter is null)
        {
            _meter = new FrameMeter(metrics);
            _collectedTimestamp = Stopwatch.GetTimestamp();
        }
        else if (Stopwatch.GetElapsedTime(_collectedTimestamp).TotalSeconds >= CollectSec)
        {
            _collectedTimestamp = Stopwatch.GetTimestamp();
            _frameRateLine = _meter.ReadLine();
        }

        if (!ui.IsEnabled)
            return;

        if (_frameRateLine.Length > 0)
            ui.DrawText(_frameRateLine);

        string debugView = debugViews.Shown;
        if (debugView != DebugViews.Final)
        {
            if (debugView != _debugView)
            {
                _debugView = debugView;
                _debugViewLine = $"View: {debugView}";
            }

            ui.DrawText(_debugViewLine);
        }

        if (world.Loading is not { } loading)
            return;

        if (loading != _loading)
        {
            _loading = loading;
            _loadingStepLine = $"    {loading.Step}";
        }

        ui.DrawText(loading.What);
        ui.DrawText(_loadingStepLine);
    }

    protected override void OnDispose() => _meter?.Dispose();
}
