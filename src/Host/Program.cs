using System.Diagnostics;
using Magic.CommandLine;
using Magic.Debugging;
using Magic.Events;
using Magic.Files;
using Magic.Graphics;
using Magic.Media;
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

    private static int Main(string[] commandLine)
    {
        // An exception nothing caught, on any thread, crashes, leaving a crash file.
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Assert.Now($"Unhandled exception: {e.ExceptionObject}");

        // The log of this process goes to a file of its own beside Magic, from here to the exit.
        using Subscription logFile = LogFile.Start(new FileSystem());
        using IDisposable loadRecording = MetricsLog.RecordLoads();

        // What outlasts a run: the app, which the commands set, the debug settings, and the world as the last run saved
        // it. The console reads and sets the debug settings, which last as the process does.
        using App app = new();
        using Subscription terminal = Terminal.Start();
        using Subscription debuggerOutput = Log.Register(new DebuggerOutput());
        Log.Verbose($"Command line args: {string.Join(", ", commandLine)}");
        DebugSettings debug = new();
        Settings settings = new(app, new FileSystem());
        using Subscription debugSettings = settings.Register(debug);
        Task<Result<byte[]>>? worldRestorePoint = null;
        string[]? launchCommands = commandLine;

        // The runs, each all new: a typed command that asks for another project or mode, or a change to the code of a
        // gem, ends the run, and the next run starts new. The exit code is 0 for a clean exit; 1 for a bad command line,
        // a job that failed or a project that does not open; and 2 at the first error under --fail-on-error.
        while (true)
        {
            (int? exitCode, worldRestorePoint) = Run(app, debug, settings, launchCommands, worldRestorePoint);
            if (exitCode is { } code)
                return code;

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
        DebugSettings debug,
        Settings settings,
        string[]? launchCommands,
        Task<Result<byte[]>>? worldRestorePoint
    )
    {
        FileSystem files = new();
        EventCoordinator events = new();
        Threads threads = new();
        using Rendering rendering = new();
        BuildCache buildCache = new(files, app);
        using Assets assets = new(files, buildCache, events, app);
        using World world = new(assets, events, threads, app);
        Cli cli = new(app, debug, settings, files, events, threads, rendering, assets, world);

        if (launchCommands is not null)
        {
            Result ran = cli.Commands.Execute(launchCommands);
            if (!ran.Ok)
            {
                Log.Critical($"Couldn't run the command line: {ran.Error}");
                return (1, null);
            }

            // Only the command line gives the owner, so Magic watches it from the first run to the end.
            if (app.Owner is { } owner)
                AppOwnerLink.WatchAsync(app, owner).FireAndForget();
        }

        if (debug.IsErrorFatal && Log.ErrorCount > 0)
            return (ExitFailed(), null);

        // A job, like new or --version, is done once it ran, and failed if it logged an error, as a project that
        // won't open does.
        if (app.IsExiting || app.Project is not { } project)
            return (Log.ErrorCount == 0 ? 0 : 1, null);

        // The world's settings, which the console reads and sets, with what the last run of the project left.
        using Subscription worldSettings = settings.Register(world);

        // The project's folder comes first, as the first winning a path two directories have, with its asset paths
        // under the project's name.
        assets.AddDirectory(IFileSystem.GetParent(project.Path), project.Name);

        // The services, which the gems the project lists join as they are made.
        ServiceCollection services = [];
        services.AddSingleton(app);
        services.AddSingleton(settings);
        services.AddSingleton<IFileSystem>(files);
        services.AddSingleton(events);
        services.AddSingleton(threads);
        services.AddSingleton(buildCache);
        services.AddSingleton(assets);
        services.AddSingleton(world);
        services.AddSingleton<ICommandRegistrar>(cli.Commands);

        Log.Info($"Running {project.Name} in {(app.IsHeadless ? "headless" : "GUI")} mode.");

        app.Start();
        Task.Run(buildCache.Sweep).FireAndForget();

        // The code of the run, which outlives the gems and the project's code that use it.
        using Assemblies assemblies = new(files);

        // The project's code is a gem, made after the gems that the project lists.
        using Gems gems = new(
            project.Gems,
            project.FindCodePath(files),
            assemblies,
            services,
            app,
            settings,
            files,
            assets,
            world,
            rendering
        );
        cli.Commands.Register(new FlushCommand(rendering, world));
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
        using Subscription renderThread = threads.Start(
            EngineThread.Render,
            () => PumpRendering(world, gems, rendering)
        );
        cli.Commands.Run(progress =>
            world.StartAsync(worldRestorePoint?.WaitAsync(app.Lifetime), progress, app.Lifetime)
        );
        using (
            threads.Start(
                EngineThread.Game,
                () => PumpGame(app, debug, world, events, assemblies, gems, cli, rendering)
            )
        )
        {
            while (!app.Lifetime.IsCancellationRequested)
            {
                PumpPlatform(app, threads);
            }
        }

        if (debug.IsErrorFatal && Log.ErrorCount > 0)
            return (ExitFailed(), null);

        // The world is saved while the gems are still whole, for a restart of this same project; they end as this run
        // does, last made first.
        Task<Result<byte[]>>? saved = app.IsExiting || app.Project != project ? null : world.StartSaveAsync();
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
        DebugSettings debug,
        World world,
        EventCoordinator events,
        Assemblies assemblies,
        Gems gems,
        Cli cli,
        Rendering rendering
    )
    {
        if (debug.IsErrorFatal && Log.ErrorCount > 0)
            app.Exit();

        if (assemblies.IsBuilt)
        {
            Log.Info("Code of the run was built again, so the run restarts.");
            app.Restart();
        }

        // The platform thread ends the game thread once it next wakes; until then no frame runs for an ended run.
        if (app.Lifetime.IsCancellationRequested)
            return;

        long start = Metrics.StepDurations.Start();
        world.Pump();
        Metrics.StepDurations.RecordSince(start, new KeyValuePair<string, object?>(Metrics.StepTag, "World"));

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
            Metrics.FrameDurations.Record(frame.AppDeltaSec);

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
        if (rendering.CanPresent)
            rendering.Publish(world);

        // The frame is published. The one wait on the render thread in a frame, so the game thread never runs more than
        // a frame ahead of it; the render thread never waits for this one. The wait ends when a render frame starts with
        // this frame, not when one ends: the game thread then has the whole render frame for its next frame. A wait for
        // the end of a render frame publishes the next frame after the render thread took the old one again, so each
        // frame draws two times.
        world.PublishedFrame = frame.Index;
        Metrics.FrameWorkDurations.RecordSince(_gameWorkStart == 0 ? hooksStart : _gameWorkStart);
        while (Volatile.Read(ref _takenFrame) < frame.Index)
        {
            _taken.WaitOne();
        }

        _gameWorkStart = Stopwatch.GetTimestamp();

        start = Metrics.StepDurations.Start();
        cli.Pump();
        Metrics.StepDurations.RecordSince(start, new KeyValuePair<string, object?>(Metrics.StepTag, "Commands"));
    }

    /// <summary>
    /// One frame of the render thread, after what was posted to it, as fast as the GPU and the display let it, never
    /// waiting for the game thread. It schedules the gems' render steps, presents the commands and tells the world
    /// which published frame it drew at least.
    /// </summary>
    private static void PumpRendering(World world, Gems gems, Rendering rendering)
    {
        uint published = world.PublishedFrame;
        Volatile.Write(ref _takenFrame, published);
        _taken.Set();
        Frame frame = NextFrame(_renderClock, _renderFrame, timeScale: 1);
        _renderFrame = frame;
        if (frame.Index > 0)
            Metrics.RenderFrameDurations.Record(frame.AppDeltaSec);

        gems.Render(frame);
        rendering.Render();
        world.DrawnFrame = published;
    }

    private static Task FlushAsync(Rendering rendering, World world)
    {
        rendering.Flush();
        return world.FlushAsync(CancellationToken.None);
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

    private sealed class FlushCommand(Rendering rendering, World world)
    {
        [ConsoleCommand(
            "flush",
            "Forgets what the renderers keep from the frames before, and frees the memory that the run holds and does not use"
        )]
        public Task FlushAsync() => Program.FlushAsync(rendering, world);
    }
}
