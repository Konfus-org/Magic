using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using Magic.CLI;
using Magic.Debugging;
using Magic.Files;
using Magic.Platform;
using Magic.Projects;
using Magic.Setting;
using Magic.Utils;

namespace Magic;

/// <summary>
/// The root of Magic: it holds the project that the process runs and how it runs it, and it plays the project, one
/// run after the other, until the process exits.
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
    private readonly ITimer _mustFinishLimit;

    internal App(IAppContext context)
    {
        Context = context;
        Time = context.Time;
        Files = context.Files;
        Folders = context.Folders;
        Log = new Log(Time);
        Assert = new Assert(Folders, Time, Log);

        // With no run, no gem gives its types yet: Core's are enough for the project file and the settings file.
        Settings = new Settings(this, Files, Folders, JsonDialect.CreateCore(), context.IsDebug, Log);

        _exiting = Track(new CancellationTokenSource());
        _lifetime = CancellationTokenSource.CreateLinkedTokenSource(_exiting.Token);
        Track(() => _lifetime.Dispose());
        _mustFinishLimit = Track(
            Time.CreateTimer(_ => ContinueExit(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan)
        );

        // The terminal is tracked last, so it ends first.
        Terminal = context.OpenTerminal(this, Log);
        Track(() => (Terminal as IDisposable)?.Dispose());
    }

    /// <summary>
    /// The name that the window shows: the value of <c>--name</c> on the command line, else the name of the project.
    /// </summary>
    /// <remarks>
    /// The gem that provides the window reads it as it makes the window, and shows nothing else.
    /// <c>set Window.Title</c> in the CLI renames a window that is already open.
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
    /// The gem that provides the window owns it. The window is valid only while the run lasts. It is set as soon as
    /// that gem is made, so a gem that reads it in its constructor takes an <see cref="IWindow"/>? too, which makes it
    /// after the gem that provides the window.
    /// </remarks>
    public IWindow? Window { get; internal set; }

    /// <summary>
    /// The app that started Magic, or null when Magic runs alone.
    /// </summary>
    /// <remarks>
    /// <c>--owner</c> on the command line sets it.
    /// </remarks>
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
    /// A token that is canceled when the run ends.
    /// </summary>
    /// <remarks>
    /// The run ends on <see cref="Exit"/>, a restart, a new project, a new mode, or an error under
    /// <c>--fail-on-error</c>. Work that belongs to the run must stop with this token.
    /// </remarks>
    public CancellationToken Lifetime => _lifetime.Token;

    internal IAppContext Context { get; }

    internal TimeProvider Time { get; }

    internal IFileSystem Files { get; }

    internal Folders Folders { get; }

    internal Log Log { get; }

    internal Assert Assert { get; }

    internal Settings Settings { get; }

    internal ITerminal Terminal { get; }

    // The world as the last run saved it, which the next run of the same project starts from. Null with none.
    internal Task<Result<byte[]>>? SavedWorld { get; set; }

    // True after Exit: the process ends when the run ends.
    internal bool IsExiting => _exiting.IsCancellationRequested;

    /// <summary>
    /// Ends the process at once with code 0, as <paramref name="asker"/> asks: the run does not end, so no gem is
    /// disposed and nothing is saved.
    /// </summary>
    public void ExitNow(string asker)
    {
        Log.Info($"Exiting immediately with code 0, as {asker} asks.");
        Context.Exit(0);
    }

    /// <summary>
    /// Ends the run and then the process.
    /// </summary>
    /// <remarks>
    /// While a <see cref="MustFinish"/> is open, the exit waits until the last one ends or passes its time limit.
    /// </remarks>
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

    /// <summary>
    /// Ends the run.
    /// </summary>
    /// <remarks>
    /// Magic then runs the project again from the start, with new gems and the settings as they are.
    /// </remarks>
    public void Restart()
    {
        lock (_lifetimeLock)
            _lifetime.Cancel();
    }

    // A MustFinish starts: an exit waits for it, up to its limit from now.
    internal void StartMustFinish(MustFinish finish)
    {
        finish.StartedTimestamp = Time.GetTimestamp();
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

    // Plays the project, each run all new, until the process exits. A restart, another project or another mode ends
    // a run, and the next run starts.
    internal int Run()
    {
        while (true)
        {
            if (FindExitCode() is { } code)
                return code;

            // The lifetime starts before the project is read, so a change of the project from here on ends this run.
            StartLifetime();
            if (Project is not { } project)
                continue;

            Log.Info($"Running {project.Name} in {(IsHeadless ? "headless" : "GUI")} mode.");
            using ProjectRun run = new(this, project);
            run.Play();
        }
    }

    // Gives the next run a new Lifetime. It is already canceled if the process exits.
    internal void StartLifetime()
    {
        lock (_lifetimeLock)
        {
            _lifetime.Dispose();
            _lifetime = CancellationTokenSource.CreateLinkedTokenSource(_exiting.Token);
        }
    }

    // Whether the next run is project again, so that it takes up the world of this run. After an error that ends the
    // process, no run is next.
    internal bool IsNext(Project project) => !IsExiting && Project == project && !Log.HasFatalError;

    // The exit code of the process, or null while the app has a project to run. With no project, a job such as new is
    // done, or the project did not open.
    private int? FindExitCode()
    {
        if (Log.HasFatalError)
        {
            Log.Critical($"Exiting with code 2 due to logged errors. Error count: {Log.ErrorCount}");

            return 2;
        }

        if (Project is null)
            return Log.ErrorCount == 0 ? 0 : 1;

        return IsExiting ? 0 : null;
    }

    // After Exit: stops the wait for each open MustFinish past its time limit, with a warning. Then exits when none is
    // open, else looks again at the next limit.
    private void ContinueExit()
    {
        lock (_mustFinishLock)
        {
            if (!_isExitAsked || _exiting.IsCancellationRequested)
                return;

            long now = Time.GetTimestamp();
            TimeSpan next = TimeSpan.MaxValue;
            ImmutableArray<MustFinish> open = _mustFinish;
            foreach (MustFinish finish in open)
            {
                TimeSpan left = finish.Limit - Time.GetElapsedTime(finish.StartedTimestamp, now);
                if (left > TimeSpan.Zero)
                {
                    next = left < next ? left : next;

                    continue;
                }

                Log.Warn(
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Exits before {finish.Name} finishes: it is open longer than {finish.Limit.TotalSeconds} s."
                    )
                );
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
