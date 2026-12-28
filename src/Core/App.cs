using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using Magic.CLI;
using Magic.CLI.BuiltIn;
using Magic.Debugging;
using Magic.Events;
using Magic.Files;
using Magic.Gem;
using Magic.Graphics;
using Magic.Media;
using Magic.Platform;
using Magic.Projects;
using Magic.Setting;
using Magic.Threading;
using Magic.Utils;
using Magic.Worlds;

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
    // 60 fixed steps a second, and at most 4 in a frame.
    private const double FixedStepSec = 1.0 / 60;

    private const int MaxFixedSteps = 4;

    // How long the platform thread waits between its turns when no platform gem waits on the OS.
    private static readonly TimeSpan _platformWait = TimeSpan.FromMilliseconds(10);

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

        Commands = new Commands(Files, JsonDialect.CreateCore(), Log);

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

    internal Commands Commands { get; }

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

    // Runs the command line that Magic starts with: open and a project, and the options that say how the process
    // runs. When it does not run, logs why and returns false. Only at launch are these the commands: a run has its own.
    internal bool Launch(string[] commandLine)
    {
        Log.Verbose($"Command line args: {string.Join(", ", commandLine)}");

        using Subscription launch = Commands.Register(Registration.Core.Name, LaunchCommands.Create(this));
        Result<string> answer = Commands.Run(commandLine);
        if (!answer.Ok)
            Log.Critical($"The command line was not run: {answer.Error}");
        else if (answer.Value.Length > 0)
            Terminal.WriteResult(answer.Value);

        return answer.Ok;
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

            // The code is loaded first, so it unloads last: after the gems that use it.
            using LoadedGems loaded = Context.LoadGems(project, Log);
            using Gems gems = new(loaded, CreateServices());
            Play(project, gems);
        }
    }

    // What outlasts a run joins its services here. Each other service is a part of Core or of a gem, made new for
    // the run.
    internal Services CreateServices()
    {
        Services services = new();
        services.Add(this);
        services.Add(Settings);
        services.Add(Files);
        services.Add(Folders);
        services.Add(Commands);
        services.Add(Terminal);
        services.Add(Time);
        services.Add(Log);
        services.Add(Assert);

        return services;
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

    // The fixed steps catch the simulation up with the frame. A fixed step sees its own time and no events.
    private static void RunFixedSteps(Gems gems, in Frame frame, ref double owedSec, ref double fixedSec)
    {
        owedSec += frame.SimDeltaSec;
        for (int step = 0; step < MaxFixedSteps && owedSec >= FixedStepSec; step++)
        {
            owedSec -= FixedStepSec;
            fixedSec += FixedStepSec;
            gems.FixedUpdate(frame with { SimSec = fixedSec, SimDeltaSec = FixedStepSec, Events = FrameEvents.None });
        }

        // What is still owed is dropped, so a slow frame does not make the next frames slower still.
        if (owedSec >= FixedStepSec)
            owedSec = 0;
    }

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

    // One run, until its lifetime ends. The world starts as the last run saved it, or from the entry point of the
    // project.
    private void Play(Project project, Gems gems)
    {
        Settings.ReportUnknownKeys();
        Task.Run(gems.Services.Get<AssetCache>().Sweep).FireAndForget(Log);
        ExitIfNoWindow();

        PumpThreads(gems);

        SaveWorldForNextRun(project, gems.Services.Get<World>());
    }

    private void ExitIfNoWindow()
    {
        if (IsHeadless || Window is not null)
            return;

        Log.Warn(
            "No gem that the project lists provides a window (IWindow), so the run is exiting. List one, or use --headless."
        );
        Exit();
    }

    // The calling thread is the game thread while the world starts, then the platform thread. It is the game thread
    // again for what ends, after the last frame of the game thread.
    private void PumpThreads(Gems gems)
    {
        Threads threads = gems.Services.Get<Threads>();
        Task<Result<byte[]>>? savedWorld = SavedWorld;
        SavedWorld = null;

        using Subscription renderThread = threads.Start(EngineThread.Render, () => PumpRenderThread(gems));
        gems.Services.Get<World>().Start(savedWorld?.WaitAsync(Lifetime), Terminal.Progress, Lifetime);
        using Subscription gameThread = threads.Start(EngineThread.Game, () => PumpGameThread(gems));

        PumpPlatformThread(gems);
    }

    // Each turn: what was posted to the thread, then the events of the OS, which the platform gem waits for.
    private void PumpPlatformThread(Gems gems)
    {
        Threads threads = gems.Services.Get<Threads>();

        while (!Lifetime.IsCancellationRequested)
        {
            threads.Pump(EngineThread.Platform);
            if (gems.Platform is { } platform)
                platform.Pump();
            else
                Lifetime.WaitHandle.WaitOne(_platformWait);
        }
    }

    // Each frame waits until the render thread has taken it. So the next frame is worked out while this one draws,
    // and the game thread never runs more than one frame ahead.
    private void PumpGameThread(Gems gems)
    {
        Threads threads = gems.Services.Get<Threads>();
        World world = gems.Services.Get<World>();
        EventCoordinator events = gems.Services.Get<EventCoordinator>();
        FrameHandoff frames = gems.Services.Get<FrameHandoff>();
        Metrics metrics = gems.Services.Get<Metrics>();

        Frame frame = default;
        double owedSec = 0;
        double fixedSec = 0;

        // When the work of the frame started: the end of the last wait for the render thread.
        long? workStart = null;
        while (threads.IsRunning(EngineThread.Game))
        {
            threads.Pump(EngineThread.Game);

            // Under --fail-on-error, the first error ends the run.
            if (Log.HasFatalError)
                Exit();

            // The platform thread ends this thread when it next wakes. Until then, an ended run gets no frame.
            if (Lifetime.IsCancellationRequested)
                continue;

            long worldStart = metrics.StepDurations.Start(Time);
            world.Pump();
            metrics.StepDurations.RecordSince(
                worldStart,
                Time,
                new KeyValuePair<string, object?>(Metrics.StepTag, "World")
            );

            frame = frame.Next(Time, world.FrameTimeScale) with
            {
                IsPaused = world.IsTimeStill,
                Events = events.Take(),
            };

            // The time before the first frame is the load's, not a frame's.
            if (frame.Index > 0)
                metrics.FrameDurations.Record(frame.AppDeltaSec);

            workStart ??= Time.GetTimestamp();
            gems.Update(frame);
            RunFixedSteps(gems, frame, ref owedSec, ref fixedSec);
            gems.LateUpdate(frame);
            frames.Publish(frame.Index);
            metrics.FrameWorkDurations.RecordSince(workStart.Value, Time);

            frames.WaitUntilTaken(frame.Index);
            workStart = Time.GetTimestamp();
        }
    }

    // The render thread never waits for the game thread: each frame draws the newest frame that was published.
    private void PumpRenderThread(Gems gems)
    {
        Threads threads = gems.Services.Get<Threads>();
        FrameHandoff frames = gems.Services.Get<FrameHandoff>();
        Metrics metrics = gems.Services.Get<Metrics>();

        Frame frame = default;
        while (threads.IsRunning(EngineThread.Render))
        {
            threads.Pump(EngineThread.Render);
            frames.Take();

            frame = frame.Next(Time, timeScale: 1);
            if (frame.Index > 0)
                metrics.RenderFrameDurations.Record(frame.AppDeltaSec);

            gems.Render(frame);
            frames.MarkDrawn();
        }
    }

    // The world is saved while the gems are still whole, when the next run is the same project.
    private void SaveWorldForNextRun(Project project, World world)
    {
        Log.Info($"Closing {project.Name} and {(IsExiting ? "exiting" : "restarting")}.");

        if (IsNext(project))
            SavedWorld = world.StartSaveAsync();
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
