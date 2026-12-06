using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.IO;
using System.Reflection;
using System.Runtime;
using Magic.Assets;
using Magic.CommandLine;
using Magic.Configuration;
using Magic.Debugging;
using Magic.Events;
using Magic.Files;
using Magic.Projects;
using Magic.Threading;
using Magic.Utils;
using Magic.Worlds;
using Microsoft.Extensions.DependencyInjection;

namespace Magic;

internal static class Program
{
    /// <summary>
    /// How long a fixed step is.
    /// </summary>
    private const double FixedStepSec = 1.0 / 60;

    /// <summary>
    /// The most fixed steps a frame runs; what the simulation owes past them is dropped.
    /// </summary>
    private const int MaxFixedSteps = 4;

    /// <summary>
    /// How long the platform thread waits between checks for posted work, when no platform gem waits on the OS.
    /// </summary>
    private static readonly TimeSpan _platformWait = TimeSpan.FromMilliseconds(10);

    private static readonly Histogram<double> _stepDuration = Metrics.Meter.CreateHistogram<double>(
        Metrics.StepDuration,
        "s",
        "One step of Core's own in the run's loop."
    );

    private static readonly Histogram<double> _frameDuration = Metrics.Meter.CreateHistogram<double>(
        Metrics.FrameDuration,
        "s",
        "From one frame to the next."
    );

    private static readonly Histogram<double> _frameWorkDuration = Metrics.Meter.CreateHistogram<double>(
        Metrics.FrameWorkDuration,
        "s",
        "The game thread's work on a frame."
    );

    private static readonly Histogram<double> _renderFrameDuration = Metrics.Meter.CreateHistogram<double>(
        Metrics.RenderFrameDuration,
        "s",
        "From one frame the render thread draws to the next, the waits for the GPU and the display among it."
    );

    /// <summary>
    /// The game thread's real time, from its first frame.
    /// </summary>
    private static readonly Stopwatch _gameClock = new();

    /// <summary>
    /// The render thread's own real time, from the first frame it draws.
    /// </summary>
    private static readonly Stopwatch _renderClock = new();

    /// <summary>
    /// Set by the render thread each time it starts a frame, for the game thread waiting to stay one frame ahead.
    /// </summary>
    private static readonly AutoResetEvent _taken = new(initialState: false);

    /// <summary>
    /// The game thread's last frame, whose clocks the next one goes on from.
    /// </summary>
    private static Frame _gameFrame;

    /// <summary>
    /// The simulation time the fixed steps have reached. Game thread.
    /// </summary>
    private static double _fixedSec;

    /// <summary>
    /// The simulation time the fixed steps still owe; dropped when it is more than <see cref="MaxFixedSteps"/> can run.
    /// Game thread.
    /// </summary>
    private static double _owedSec;

    /// <summary>
    /// When the last wait for the render thread ended, 0 before the first frame's: where a frame's work starts. Game
    /// thread.
    /// </summary>
    private static long _gameWorkStart;

    /// <summary>
    /// The last frame the render thread drew, whose clocks the next one goes on from.
    /// </summary>
    private static Frame _renderFrame;

    /// <summary>
    /// The published frame that the render thread took for the frame it draws now. The render thread writes it, and
    /// the game thread reads it.
    /// </summary>
    private static uint _takenFrame;

    /// <summary>
    /// Loads the project's own code from <paramref name="path"/>, which <paramref name="assemblies"/> has, and registers
    /// it with the code and the assets until the subscription is disposed. Null when it has no code, or the code does not
    /// load.
    /// </summary>
    private static Subscription? LoadProjectCode(
        Project project,
        string? path,
        AssetManager assets,
        Assemblies assemblies
    )
    {
        if (path is null)
            return null;

        Result<Assembly> code = assemblies.Load(Path.GetFileNameWithoutExtension(path));
        if (!code.Ok)
        {
            Log.Error($"The code of {project.Name} was not loaded from {path}: {code.Error}");

            return null;
        }

        assets.Register(code.Value);
        Log.Info($"Loaded the code of {project.Name} from {path}.");

        return Assemblies.Register(code.Value);
    }

    private static int Main(string[] commandLine)
    {
        GCSettings.LatencyMode = GCLatencyMode.LowLatency;

        // An exception nothing caught, on any thread, crashes, leaving a crash file.
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Assert.Now($"Unhandled exception: {e.ExceptionObject}");

        // The log of this process goes to a file of its own beside Magic, from here to the exit.
        using Subscription logFile = LogFile.Start(new FileSystem());
        using IDisposable loadRecording = MetricsLog.RecordLoads();
        Log.Verbose($"Command line args: {string.Join(", ", commandLine)}");

        // What outlasts a run: the app, which the commands set, the gems' settings, the runtime state that the last run
        // left, and the world as the last run saved it. The app's state, which the console reads and sets, lasts as the
        // app does.
        using App app = new();
        Settings settings = new(app, new FileSystem());
        RuntimeStates states = new(app);
        using Subscription appState = states.Register(app);
        Task<Result<byte[]>>? worldRestorePoint = null;
        string[]? launchCommands = commandLine;

        // The runs, each all new: a typed command that asks for another project or mode, or a change to the code of a
        // gem, ends the run, and the next run starts new. The exit code is 0 for a clean exit; 1 for a bad command line,
        // a job that failed or a project that does not open; and 2 at the first error under --fail-on-error.
        while (true)
        {
            (int? exitCode, worldRestorePoint) = Run(app, settings, states, launchCommands, worldRestorePoint);
            if (exitCode is { } code)
            {
                Log.Flush();
                return code;
            }

            launchCommands = null;
        }
    }

    /// <summary>
    /// One run, all new: the command line first when it is given, then the project until its run ends.
    /// </summary>
    /// <remarks>
    /// It returns the process's exit code, or null and the world as this run saved it when the next run must start.
    /// It is a method of its own because, in Main's loop, CA2000 falsely reports the world as not disposed
    /// (dotnet/roslyn-analyzers#7047).
    /// </remarks>
    private static (int? ExitCode, Task<Result<byte[]>>? WorldRestorePoint) Run(
        App app,
        Settings settings,
        RuntimeStates states,
        string[]? launchCommands,
        Task<Result<byte[]>>? worldRestorePoint
    )
    {
        FileSystem files = new();
        EventCoordinator events = new();
        Threads threads = new();
        Caches caches = new(files, app);
        using AssetManager assets = new(files, caches, events, app);
        using World world = new(assets, events, threads, app);
        Cli cli = new(app, settings, states, files, events, assets, world);

        if (launchCommands is not null)
        {
            Result ran = cli.Execute(launchCommands);
            if (!ran.Ok)
            {
                Log.Critical($"Couldn't run the command line: {ran.Error}");
                return (1, null);
            }

            // Only the command line gives the owner, so Magic watches it from the first run to the end.
            if (app.Owner is { } owner)
                AppOwnerLink.WatchAsync(app, owner).FireAndForget();
        }

        if (app.HasFailed)
            return (ExitFailed(), null);

        // A job, like new or --version, is done once it ran, and failed if it logged an error, as a project that
        // won't open does.
        if (app.IsExiting || app.Project is not { } project)
            return (Log.ErrorCount == 0 ? 0 : 1, null);

        // The world's state, which the console reads and sets, with what the last run of the project left.
        using Subscription worldState = states.Register(world);

        // The project's folder comes first, as the first winning a path two directories have.
        assets.Register(files.GetParent(project.Path));

        // The services, which the gems the project lists join as they are made.
        ServiceCollection services = [];
        services.AddSingleton(app);
        services.AddSingleton(settings);
        services.AddSingleton<IFileSystem>(files);
        services.AddSingleton(events);
        services.AddSingleton(threads);
        services.AddSingleton(caches);
        services.AddSingleton(assets);
        services.AddSingleton(world);
        services.AddSingleton(cli.Commands);

        Log.Info($"Running {project.Name} in {(app.IsHeadless ? "headless" : "GUI")} mode.");

        app.StartRun();
        Task.Run(caches.Sweep).FireAndForget();

        // The code of the run, which outlives the gems and the project's code that use it.
        using Assemblies assemblies = new(files);

        // The project's code is added before the gems' code can load, so each finds the other.
        string? projectCodePath = project.FindCodePath(files);
        if (projectCodePath is not null)
            assemblies.Add(projectCodePath);

        using Gems gems = new(project.Gems, assemblies, services, app, settings, states, files, assets, world);
        using Subscription? projectCode = LoadProjectCode(project, projectCodePath, assets, assemblies);
        settings.ReportUnknownKeys();

        // A run with a window needs a gem that provides the window.
        if (!app.IsHeadless && app.Window is null)
        {
            Log.Warn(
                $"{project.Name} has no gem that provides a window, so the run is exiting. List one, or use --headless."
            );
            app.Exit();
        }

        // The frames start new with each run: time begins with its first frame, not with what was loaded before it.
        _gameClock.Reset();
        _renderClock.Reset();
        _gameFrame = default;
        _renderFrame = default;
        _fixedSec = 0;
        _owedSec = 0;
        _gameWorkStart = 0;
        _takenFrame = 0;

        // The engine's threads. The render thread draws the newest frame that the game thread published, until the run
        // ends, before the gems do. The world starts on this thread while this thread is still the game thread. Then the
        // game thread runs the frames, and this thread, the platform thread, pumps the OS's events until the run ends.
        // Then the game thread's last frame finishes, and this thread is the game thread for what ends.
        using Subscription renderThread = threads.Start(EngineThread.Render, () => PumpRendering(world, gems));
        world.StartAsync(worldRestorePoint?.WaitAsync(app.Lifetime), Terminal.Progress, app.Lifetime).FireAndForget();
        using (threads.Start(EngineThread.Game, () => PumpGame(app, world, events, assemblies, gems, cli)))
        {
            while (!app.Lifetime.IsCancellationRequested)
            {
                PumpPlatform(app, threads);
            }
        }

        if (app.HasFailed)
            return (ExitFailed(), null);

        // The world is saved while the gems are still whole, for a restart of this same project; they end as this run
        // does, last made first.
        Task<Result<byte[]>>? saved = app.IsExiting || app.Project != project ? null : world.SaveAsync();
        Log.Info($"Closing {project.Name} and {(app.IsExiting ? "exiting" : "restarting")}.");

        return (app.IsExiting ? 0 : null, saved);

        static int ExitFailed()
        {
            Log.Critical($"Exiting with code 2 due to logged errors. Error count: {Log.ErrorCount}");

            return 2;
        }
    }

    /// <summary>
    /// One turn of the platform thread: what was posted to it, then the OS's events through the platform gem, which
    /// waits for them. With no platform gem, it waits a short time for the run to end.
    /// </summary>
    private static void PumpPlatform(App app, Threads threads)
    {
        threads.Pump(EngineThread.Platform);
        if (app.Platform is { } platform)
            platform.Pump();
        else
            app.Lifetime.WaitHandle.WaitOne(_platformWait);
    }

    /// <summary>
    /// One frame of the game thread, after what was posted to it: the world, then every gem's hooks but Render with the
    /// fixed steps that the simulation owes, then the frame is published, and the commands. It waits until the render
    /// thread has taken the frame, so the next frame is worked out while this one draws, and the frames run at the render
    /// thread's pace. Core's own steps are timed for whatever listens, and the gems' hooks are timed one by one. Under
    /// --fail-on-error, the first error logged ends the run, and the exit code says so.
    /// </summary>
    private static void PumpGame(
        App app,
        World world,
        EventCoordinator events,
        Assemblies assemblies,
        Gems gems,
        Cli cli
    )
    {
        if (app.HasFailed)
            app.Exit();

        if (assemblies.IsBuilt)
        {
            Log.Info("Code of the run was built again, so the run restarts.");
            app.Restart();
        }

        // The platform thread ends the game thread once it next wakes; until then no frame runs for an ended run.
        if (app.Lifetime.IsCancellationRequested)
            return;

        long start = _stepDuration.Start();
        world.Pump();
        _stepDuration.RecordSince(start, new KeyValuePair<string, object?>(Metrics.StepTag, "World"));

        // The frame. While the loading screen shows, no domain is open, and time runs as it is, so it moves however the
        // world it replaces was paused. Behind the full cover, the loading screen and the world that arrives stand still
        // until the cover starts to fade into them.
        bool isLoadingScreen = world.IsLoading && world.Domains.IsEmpty;
        bool isPaused = world.CoverOpacity >= 1 || (world.IsPaused && !isLoadingScreen);
        float timeScale = isLoadingScreen ? 1 : world.TimeScale;
        Frame frame = NextFrame(_gameClock, _gameFrame, isPaused ? 0 : timeScale) with
        {
            IsPaused = isPaused,
            Events = events.Take(),
        };
        _gameFrame = frame;

        // The first frame's time is the load's before it, not a frame's.
        if (_gameWorkStart != 0)
            _frameDuration.Record(frame.AppDeltaSec);

        // The gems' hooks before Render. The fixed steps catch the simulation up with the frame, at most MaxFixedSteps
        // of them, and what is owed past those is dropped. A fixed step sees its own time and no messages.
        long hooksStart = Stopwatch.GetTimestamp();
        gems.Update(frame);
        _owedSec += frame.SimDeltaSec;
        for (int step = 0; step < MaxFixedSteps && _owedSec >= FixedStepSec; step++)
        {
            _owedSec -= FixedStepSec;
            _fixedSec += FixedStepSec;
            gems.FixedUpdate(frame with { SimSec = _fixedSec, SimDeltaSec = FixedStepSec, Events = FrameEvents.None });
        }

        if (_owedSec >= FixedStepSec)
            _owedSec = 0;

        gems.LateUpdate(frame);

        // The frame is published. The one wait on the render thread in a frame, so the game thread never runs more than
        // a frame ahead of it; the render thread never waits for this one. The wait ends when a render frame starts with
        // this frame, not when one ends: the game thread then has the whole render frame for its next frame. A wait for
        // the end of a render frame publishes the next frame after the render thread took the old one again, so each
        // frame draws two times.
        world.PublishedFrame = frame.Index;
        _frameWorkDuration.RecordSince(_gameWorkStart == 0 ? hooksStart : _gameWorkStart);
        while (Volatile.Read(ref _takenFrame) < frame.Index)
        {
            _taken.WaitOne();
        }

        _gameWorkStart = Stopwatch.GetTimestamp();

        start = _stepDuration.Start();
        cli.Pump();
        _stepDuration.RecordSince(start, new KeyValuePair<string, object?>(Metrics.StepTag, "Commands"));
    }

    /// <summary>
    /// One frame of the render thread, after what was posted to it, as fast as the GPU and the display let it, never
    /// waiting for the game thread. It takes the newest published frame and wakes the game thread, if that waits for it.
    /// Then every gem's Render and the GPU's present, and it tells the world which published frame it drew at least, the
    /// gems taking what was published when it began or newer.
    /// </summary>
    private static void PumpRendering(World world, Gems gems)
    {
        uint published = world.PublishedFrame;
        Volatile.Write(ref _takenFrame, published);
        _taken.Set();
        Frame frame = NextFrame(_renderClock, _renderFrame, timeScale: 1);
        _renderFrame = frame;
        if (frame.Index > 0)
            _renderFrameDuration.Record(frame.AppDeltaSec);

        gems.Render(frame);
        world.DrawnFrame = published;
    }

    /// <summary>
    /// The frame after <paramref name="last"/> on <paramref name="clock"/>, which starts with the first one. The simulation
    /// moves by the real time since <paramref name="last"/>, times <paramref name="timeScale"/>.
    /// </summary>
    private static Frame NextFrame(Stopwatch clock, in Frame last, float timeScale)
    {
        bool isFirst = !clock.IsRunning;
        clock.Start();
        double nowSec = clock.Elapsed.TotalSeconds;
        double simDeltaSec = (nowSec - last.AppSec) * timeScale;

        return new()
        {
            Index = isFirst ? 0 : last.Index + 1,
            AppSec = nowSec,
            AppDeltaSec = nowSec - last.AppSec,
            SimSec = last.SimSec + simDeltaSec,
            SimDeltaSec = simDeltaSec,
        };
    }
}
