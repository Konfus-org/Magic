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
public sealed class App : Disposable, IRunOptions
{
    // Exit cancels it. That also cancels the Lifetime of each run.
    private readonly CancellationTokenSource _exiting;

    private CancellationTokenSource _lifetime;

    internal App()
    {
        _exiting = Track(new CancellationTokenSource());
        _lifetime = CancellationTokenSource.CreateLinkedTokenSource(_exiting.Token);
        Track(() => _lifetime.Dispose());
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
    /// Whether the run exits with code 2 once an error is logged.
    /// </summary>
    public bool ShouldExitOnError { get; set; }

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

    internal bool HasFailed => ShouldExitOnError && Log.ErrorCount > 0;

    Log.Level IRunOptions.Verbosity
    {
        get => Log.MinLevel;
        set => Log.MinLevel = value;
    }

    public void Exit() => _exiting.Cancel();

    // Ends the run. Magic then runs the project again from the start.
    internal void Restart() => _lifetime.Cancel();

    // Gives the next run a new Lifetime. It is already cancelled if the process exits.
    internal void Start()
    {
        _lifetime.Dispose();
        _lifetime = CancellationTokenSource.CreateLinkedTokenSource(_exiting.Token);
    }
}

/// <summary>
/// The app that started Magic and keeps it running, for example an editor. Magic exits when the owner stops sending.
/// </summary>
/// <param name="Name">The name of the owner, which the log shows.</param>
/// <param name="Port">The port on this computer that the owner listens on. A gem can connect to it.</param>
public sealed record AppOwner(string Name, int Port);
