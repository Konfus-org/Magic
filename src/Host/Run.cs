using System.Diagnostics;
using Magic.CommandLine;
using Magic.Debugging;
using Magic.Development;
using Magic.Events;
using Magic.Files;
using Magic.Graphics;
using Magic.Projects;
using Magic.Threading;
using Magic.Utils;
using Magic.Worlds;

namespace Magic;

/// <summary>
/// One run of a project, all new: its services, its gems and its frames, until the run ends.
/// </summary>
internal sealed class Run
{
    /// <summary>
    /// How long the platform thread waits between checks for posted work, when no platform gem waits on the OS.
    /// </summary>
    private static readonly TimeSpan _platformWait = TimeSpan.FromMilliseconds(10);

    private readonly App _app;

    private readonly World _world;

    private readonly EventCoordinator _events;

    private readonly Gems _gems;

    private readonly FrameHandoff _frames;

    private readonly Threads _threads;

    private readonly ITerminal _terminal;

    /// <summary>
    /// The game thread's real time, from its first frame: time begins with the first frame of the run, not with what
    /// was loaded before it.
    /// </summary>
    private readonly Stopwatch _gameClock = new();

    /// <summary>
    /// The render thread's own real time, from the first frame it draws.
    /// </summary>
    private readonly Stopwatch _renderClock = new();

    private readonly FrameClock _gameFrames = new();

    private readonly FrameClock _renderFrames = new();

    /// <summary>
    /// 60 steps a second, and at most 4 in a frame.
    /// </summary>
    private readonly FixedSteps _fixedSteps = new(1.0 / 60, 4);

    /// <summary>
    /// When the last wait for the render thread ended, 0 before the first frame's: where a frame's work starts. Game
    /// thread.
    /// </summary>
    private long _gameWorkStart;

    private Run(App app, Services services, Gems gems)
    {
        _app = app;
        _gems = gems;
        _world = services.Get<World>();
        _events = services.Get<EventCoordinator>();
        _frames = services.Get<FrameHandoff>();
        _threads = services.Get<Threads>();
        _terminal = services.Get<ITerminal>();
    }

    /// <summary>
    /// Runs the project that <paramref name="app"/> holds until the run ends: on an exit, a restart, another project or
    /// another mode.
    /// </summary>
    /// <remarks>
    /// The world starts from <paramref name="worldRestorePoint"/>, the world as the last run saved it, or from the
    /// entry point of the project. At the end it holds the world as this run saved it when the next run is the same
    /// project again, else null.
    /// </remarks>
    public static void Play(
        App app,
        Settings settings,
        FileSystem files,
        ITerminal terminal,
        ref Task<Result<byte[]>>? worldRestorePoint
    )
    {
        // The run's lifetime starts before the project is read, so a change of the project from here on ends this run.
        Task<Result<byte[]>>? restorePoint = worldRestorePoint;
        worldRestorePoint = null;
        app.Start();
        if (app.Project is not { } project)
            return;

        // What outlives a run joins its services here. Each other service is a part of Core or of a gem, made new for
        // the run.
        Services services = new();
        services.Add(app);
        services.Add(settings);
        services.Add<IFileSystem>(files);
        services.Add(terminal);

        Log.Info($"Running {project.Name} in {(app.IsHeadless ? "headless" : "GUI")} mode.");

        // The code of the run, which outlives the gems and the project's code that use it.
        using Assemblies assemblies = new(files);

        // The project's code is a gem, made after the gems that the project lists.
        List<RegisteredGem> registered = GemRegistry.Register(
            assemblies,
            files,
            project.Gems,
            project.FindCodePath(files)
        );
        using Gems gems = new(registered, services);
        settings.ReportUnknownKeys();
        Task.Run(services.Get<BuildCache>().Sweep).FireAndForget();

        // A run with a window needs a gem that provides the window.
        if (!app.IsHeadless && app.Window is null)
        {
            Log.Warn(
                $"{project.Name} has no gem that provides a window, so the run is exiting. List one, or use --headless."
            );
            app.Exit();
        }

        Run run = new(app, services, gems);
        run.PumpThreads(restorePoint);

        // The world is saved while the gems are still whole, for a restart of this same project; they end as this run
        // does, last made first. No world is saved after an error that ends the process.
        bool isSameNext = !app.IsExiting && app.Project == project && !Log.HasFatalError;
        Log.Info($"Closing {project.Name} and {(app.IsExiting ? "exiting" : "restarting")}.");

        if (isSameNext)
            worldRestorePoint = run._world.StartSaveAsync();
    }

    /// <summary>
    /// Runs the engine's threads until the run ends.
    /// </summary>
    /// <remarks>
    /// The render thread draws the newest frame that the game thread published, until the run ends, before the gems
    /// do. The world starts on this thread while this thread is still the game thread. Then the game thread runs the
    /// frames, and this thread, the platform thread, pumps the OS's events until the run ends. Then the game thread's
    /// last frame finishes, and this thread is the game thread for what ends.
    /// </remarks>
    private void PumpThreads(Task<Result<byte[]>>? worldRestorePoint)
    {
        using Subscription renderThread = _threads.Start(EngineThread.Render, PumpRendering);
        _world.Start(worldRestorePoint?.WaitAsync(_app.Lifetime), _terminal.Progress, _app.Lifetime);
        using Subscription gameThread = _threads.Start(EngineThread.Game, PumpGame);
        while (!_app.Lifetime.IsCancellationRequested)
        {
            PumpPlatform();
        }
    }

    /// <summary>
    /// One turn of the platform thread: what was posted to it, then the OS's events through the platform gem, which
    /// waits for them. With no platform gem, it waits a short time for the run to end.
    /// </summary>
    private void PumpPlatform()
    {
        _threads.Pump(EngineThread.Platform);
        if (_app.Platform is { } platform)
            platform.Pump();
        else
            _app.Lifetime.WaitHandle.WaitOne(_platformWait);
    }

    /// <summary>
    /// One frame of the game thread, after what was posted to it: the world, then every gem's hooks but Render with the
    /// fixed steps that the simulation owes, then the frame is published. It waits until the render thread has taken
    /// the frame, so the next frame is worked out while this one draws, and the frames run at the render thread's
    /// pace. Core's own steps are timed for whatever listens, and the gems' hooks are timed one by one. Under
    /// --fail-on-error, the first error logged ends the run, and the exit code says so.
    /// </summary>
    private void PumpGame()
    {
        if (Log.HasFatalError)
            _app.Exit();

        // The platform thread ends the game thread once it next wakes; until then no frame runs for an ended run.
        if (_app.Lifetime.IsCancellationRequested)
            return;

        long start = Metrics.StepDurations.Start();
        _world.Pump();
        Metrics.StepDurations.RecordSince(start, new KeyValuePair<string, object?>(Metrics.StepTag, "World"));

        // The frame, with the time of the world as the world gives it.
        _gameClock.Start();
        Frame frame = _gameFrames.Next(_gameClock.Elapsed.TotalSeconds, _world.FrameTimeScale) with
        {
            IsPaused = _world.IsTimeStill,
            Events = _events.Take(),
        };

        // The first frame's time is the load's before it, not a frame's.
        if (_gameWorkStart != 0)
            Metrics.FrameDurations.Record(frame.AppDeltaSec);

        // The gems' hooks before Render. The fixed steps catch the simulation up with the frame. A fixed step sees its
        // own time and no messages.
        long hooksStart = Stopwatch.GetTimestamp();
        _gems.Update(frame);
        _fixedSteps.Owe(frame.SimDeltaSec);
        while (_fixedSteps.TryStep())
        {
            _gems.FixedUpdate(
                frame with
                {
                    SimSec = _fixedSteps.Sec,
                    SimDeltaSec = _fixedSteps.StepSec,
                    Events = FrameEvents.None,
                }
            );
        }

        _gems.LateUpdate(frame);

        // The frame is published, also in a run where nothing draws the world. The one wait on the render thread in a
        // frame, so the game thread never runs more than a frame ahead of it; the render thread never waits for this
        // one.
        _frames.Publish(frame.Index);
        Metrics.FrameWorkDurations.RecordSince(_gameWorkStart == 0 ? hooksStart : _gameWorkStart);
        _frames.WaitUntilTaken(frame.Index);
        _gameWorkStart = Stopwatch.GetTimestamp();
    }

    /// <summary>
    /// One frame of the render thread, after what was posted to it, as fast as the GPU and the display let it, never
    /// waiting for the game thread. It takes the newest published frame, schedules the gems' render steps and presents
    /// the commands.
    /// </summary>
    private void PumpRendering()
    {
        _frames.Take();
        _renderClock.Start();
        Frame frame = _renderFrames.Next(_renderClock.Elapsed.TotalSeconds, timeScale: 1);
        if (frame.Index > 0)
            Metrics.RenderFrameDurations.Record(frame.AppDeltaSec);

        _gems.Render(frame);
        _frames.MarkDrawn();
    }
}
