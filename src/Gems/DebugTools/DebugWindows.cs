using System.Diagnostics;
using System.Linq;
using Magic.Debugging;
using Magic.Graphics.Output;
using Magic.Input;
using Magic.Projects;
using Magic.Utils;
using Magic.Worlds;

namespace Magic.DebugTools;

/// <summary>
/// Draws the debug lines and windows over what the meters measure, each shown by its flag in
/// <see cref="OpenWindows"/>.
/// </summary>
/// <remarks>
/// A key of <see cref="DebugToolsSettings"/> turns each on and off: the frame rate and memory line, on from the start
/// in a Debug build, the stats window and the window of every gem's settings. Without input, no key works. It listens
/// to the meters only while the counter or the stats window shows, and collects them each
/// <see cref="StatsCollectSec"/>.
/// </remarks>
internal sealed class DebugWindows : Disposable
{
    /// <summary>
    /// Seconds between refreshes of the counter's and the stats window's numbers.
    /// </summary>
    private const float StatsCollectSec = 0.5f;

    private readonly DebugToolsSettings _settings;

    private readonly OpenWindows _open;

    private readonly IDebugUI _ui;

    private readonly IInput? _input;

    private readonly World _world;

    private readonly DebugViews _debugViews;

    private readonly StatsWindow _stats;

    private readonly SettingsWindow _settingsWindow;

    /// <summary>
    /// What listens to the meters, while the counter or the stats window shows; null while neither does.
    /// </summary>
    private MetricsReader? _metrics;

    /// <summary>
    /// When the meters were last collected, 0 before the first time.
    /// </summary>
    private long _collectedTimestamp;

    /// <summary>
    /// The load whose step <see cref="_loadingStepLine"/> shows, so the line is made once for each step.
    /// </summary>
    private LoadingText? _loading;

    private string _loadingStepLine = string.Empty;

    /// <summary>
    /// The identity of the debug view that <see cref="_debugViewLine"/> names, so the line is made once for each view.
    /// </summary>
    private Guid? _debugView;

    private string _debugViewLine = string.Empty;

    public DebugWindows(
        DebugToolsSettings settings,
        OpenWindows open,
        Settings allSettings,
        IDebugUI ui,
        IInput? input,
        World world,
        DebugViews debugViews
    )
    {
        _settings = settings;
        _open = open;
        _ui = ui;
        _input = input;
        _world = world;
        _debugViews = debugViews;
        Track(() => _metrics?.Dispose());
        _stats = new StatsWindow(ui);
        _settingsWindow = new SettingsWindow(ui, allSettings, debugViews);
    }

    /// <summary>
    /// Turns the lines and windows on and off by their keys, collects the meters when due, and draws what shows.
    /// </summary>
    /// <remarks>
    /// While the debug UI is hidden, the keys do nothing and the meters are not collected, so the UI comes back as it
    /// was.
    /// </remarks>
    internal void Update()
    {
        bool isShown = _ui.IsEnabled;
        if (isShown && _input is not null && _input[_settings.CounterKey].WasPressed)
            _open.IsCounterShown = !_open.IsCounterShown;

        if (isShown && _input is not null && _input[_settings.StatsKey].WasPressed)
            _open.IsStatsOpen = !_open.IsStatsOpen;

        if (isShown && _input is not null && _input[_settings.SettingsKey].WasPressed)
            _open.IsSettingsOpen = !_open.IsSettingsOpen;

        // Collect what the meters measured every so often, while anything shows.
        if (!isShown || (!_open.IsCounterShown && !_open.IsStatsOpen))
        {
            _metrics?.Dispose();
            _metrics = null;
        }
        else if (Stopwatch.GetElapsedTime(_collectedTimestamp).TotalSeconds >= StatsCollectSec)
        {
            _metrics ??= new MetricsReader();
            _collectedTimestamp = Stopwatch.GetTimestamp();
            _stats.Refresh(_metrics.Collect());
        }

        if (!isShown)
            return;

        _open.IsStatsOpen = _stats.Draw(_open.IsStatsOpen);
        _open.IsSettingsOpen = _settingsWindow.Draw(_open.IsSettingsOpen);
    }

    /// <summary>
    /// Has the debug UI show the frame rate and memory line, while it shows, the debug view that shows, and what a load
    /// of the world does, from the next frame.
    /// </summary>
    /// <remarks>
    /// Call it after the debug UI took the frame's lines: the lines are then the first reported for the next frame, so
    /// they show over every line that Core and the gems report in that frame.
    /// </remarks>
    internal void ReportLines()
    {
        if (!_ui.IsEnabled)
            return;

        if (_open.IsCounterShown)
            _ui.Text(_stats.CounterLine);

        if (_debugViews.Shown is { } id && _debugViews.All.FirstOrDefault(view => view.Id == id) is { } view)
        {
            if (id != _debugView)
            {
                _debugView = id;
                _debugViewLine = $"View: {view.Summary}";
            }

            _ui.Text(_debugViewLine);
        }

        if (_world.Loading is not { } loading)
            return;

        if (loading != _loading)
        {
            _loading = loading;
            _loadingStepLine = $"    {loading.Step}";
        }

        _ui.Text(loading.What);
        _ui.Text(_loadingStepLine);
    }
}
