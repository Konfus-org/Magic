using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Linq;
using Magic.Debugging;
using Magic.Platform;
using Magic.Projects;
using Magic.Utils;

namespace Magic;

/// <summary>
/// Holds the project that the process runs, how it runs it, and whether the process goes on.
/// </summary>
/// <remarks>
/// Commands change it at launch and while it runs. It lasts for the whole process, so a value that a command sets stays
/// set across runs.
/// </remarks>
public sealed class App : Disposable
{
    // Exit cancels it. That also cancels the Lifetime of each run.
    private readonly CancellationTokenSource _exiting;

    private CancellationTokenSource _lifetime;

    // What the exit waits for: each open MustFinish, written whole. With _isExitAsked, under _mustFinishLock.
    private ImmutableArray<MustFinish> _mustFinish = [];

    private readonly Lock _mustFinishLock = new();

    // The owner asks for a restart from its own thread, while the game thread can be making the next run's lifetime.
    private readonly Lock _lifetimeLock = new();

    // True after Exit.
    private bool _isExitAsked;

    // After Exit, fires at the next time limit of an open MustFinish.
    private readonly Timer _mustFinishLimit;

    internal App()
    {
        _exiting = Track(new CancellationTokenSource());
        _lifetime = CancellationTokenSource.CreateLinkedTokenSource(_exiting.Token);
        Track(() => _lifetime.Dispose());
        _mustFinishLimit = Track(new Timer(_ => ContinueExit()));
    }

    /// <summary>
    /// The name that the window shows: the value of <c>--name</c> on the command line, else the name of the project.
    /// </summary>
    /// <remarks>
    /// The gem that provides the window reads it as it makes the window, and shows nothing else.
    /// <c>set Window.Title</c> in the console renames a window that is already open.
    /// </remarks>
    public string Name
    {
        get => field.Length > 0 ? field : Project?.Name ?? string.Empty;
        internal set;
    } = string.Empty;

    /// <summary>
    /// The project to run, as read from its <c>.magic</c> file, or null until a project opens.
    /// </summary>
    /// <remarks>
    /// If you set a different project, the run ends and Magic runs the new project next. If you set the same file
    /// again, nothing changes.
    /// </remarks>
    public Project? Project
    {
        get;
        set
        {
            if (value?.Path == field?.Path)
                return;

            field = value;
            Restart();
        }
    }

    /// <summary>
    /// The window that the run draws into, or null when the run is headless.
    /// </summary>
    /// <remarks>
    /// The gem that provides the window owns it. The window is valid only while the run lasts. It is set as soon as that
    /// gem is made, so a gem that reads it in its constructor takes an <see cref="IWindow"/>? too, which makes it after
    /// the gem that provides the window.
    /// </remarks>
    public IWindow? Window { get; internal set; }

    /// <summary>
    /// The app that started Magic, or null when Magic runs alone. <c>--owner</c> on the command line sets it.
    /// </summary>
    public AppOwner? Owner { get; internal set; }

    /// <summary>
    /// Whether the run was asked to run without a window, as <c>--headless</c> on the command line asks.
    /// </summary>
    /// <remarks>
    /// Only the gem that provides the window reads it, as it makes the window. Everything else reads
    /// <see cref="Window"/>, which is null when the run has no window. If you change it, the run ends and Magic runs it
    /// again in the new mode.
    /// </remarks>
    public bool IsHeadless
    {
        get;
        set
        {
            if (value == field)
                return;

            field = value;
            Restart();
        }
    }

    /// <summary>
    /// A token that is cancelled when the run ends.
    /// </summary>
    /// <remarks>
    /// The run ends on <see cref="Exit"/>, a restart, a new project, a new mode, or an error under
    /// <c>--fail-on-error</c>. Work that belongs to the run must stop with this token.
    /// </remarks>
    public CancellationToken Lifetime => _lifetime.Token;

    // True after Exit: the process ends when the run ends.
    internal bool IsExiting => _exiting.IsCancellationRequested;

    // Pumps the OS events on the platform thread while the run lasts. The gem that provides it owns it.
    internal IPlatform? Platform { get; set; }

    /// <summary>
    /// Ends the run and then the process. While a <see cref="MustFinish"/> is open, the exit waits until the last one
    /// ends or passes its time limit.
    /// </summary>
    public void Exit()
    {
        lock (_mustFinishLock)
        {
            if (_mustFinish.Length > 0 && !_isExitAsked)
            {
                Log.Info(
                    $"Exits when {string.Join(" and ", _mustFinish.Select(finish => finish.Name))} finishes.",
                    onScreen: true
                );
            }

            _isExitAsked = true;
        }

        ContinueExit();
    }

    // A MustFinish starts: an exit waits for it.
    internal void StartMustFinish(MustFinish finish)
    {
        lock (_mustFinishLock)
        {
            _mustFinish = _mustFinish.Add(finish);
        }

        ContinueExit();
    }

    // A MustFinish ends: the exit that waits for it goes on once no other is open.
    internal void EndMustFinish(MustFinish finish)
    {
        lock (_mustFinishLock)
        {
            _mustFinish = _mustFinish.Remove(finish);
        }

        ContinueExit();
    }

    // Ends the run. Magic then runs the project again from the start.
    internal void Restart()
    {
        lock (_lifetimeLock)
            _lifetime.Cancel();
    }

    // Gives the next run a new Lifetime. It is already cancelled if the process exits.
    internal void Start()
    {
        lock (_lifetimeLock)
        {
            _lifetime.Dispose();
            _lifetime = CancellationTokenSource.CreateLinkedTokenSource(_exiting.Token);
        }
    }

    // After Exit: stops the wait for each open MustFinish past its time limit, with a warning. Then exits when none is
    // open, else looks again at the next limit.
    private void ContinueExit()
    {
        lock (_mustFinishLock)
        {
            if (!_isExitAsked || _exiting.IsCancellationRequested)
                return;

            long now = Stopwatch.GetTimestamp();
            TimeSpan next = TimeSpan.MaxValue;
            ImmutableArray<MustFinish> open = _mustFinish;
            foreach (MustFinish finish in open)
            {
                TimeSpan left = finish.Limit - Stopwatch.GetElapsedTime(finish.Started, now);
                if (left > TimeSpan.Zero)
                {
                    next = left < next ? left : next;

                    continue;
                }

                Log.Warn($"Exits before {finish.Name} finishes: it is open longer than {finish.Limit.TotalSeconds} s.");
                _mustFinish = _mustFinish.Remove(finish);
            }

            if (_mustFinish.Length > 0)
            {
                _mustFinishLimit.Change(next, Timeout.InfiniteTimeSpan);

                return;
            }
        }

        _exiting.Cancel();
    }
}

/// <summary>
/// The app that started Magic and holds its standard input and output, for example an editor.
/// </summary>
/// <remarks>
/// The terminal then neither reads the input nor writes results to the output, so a gem such as Bridge can speak to
/// the owner on them.
/// </remarks>
/// <param name="Name">The name of the owner, which the log shows.</param>
public sealed record AppOwner(string Name)
{
    /// <summary>
    /// What the gem that speaks to the owner keeps across the runs, such as the handshake and the frame pipe: the
    /// gem's code unloads with each run, and the owner does not start again. Any thread.
    /// </summary>
    /// <remarks>
    /// Keep only the framework's types in it, so the gem's code can still unload.
    /// </remarks>
    public ConcurrentDictionary<string, object> Kept { get; } = new();
}
