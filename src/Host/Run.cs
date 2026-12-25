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
internal static class Run
{
    // 60 fixed steps a second, and at most 4 in a frame.
    private const double FixedStepSec = 1.0 / 60;

    private const int MaxFixedSteps = 4;

    // How long the platform thread waits between checks for posted work, when no platform gem waits on the OS.
    private static readonly TimeSpan _platformWait = TimeSpan.FromMilliseconds(10);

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

        // The project's code is a gem, made after the gems that the project lists. The code of the run outlives the
        // gems and the project's code that use it, so it unloads last.
        (List<RegisteredGem> registered, Dictionary<string, CodeLoadContext> code) = GemRegistry.Register(
            files,
            project.Gems,
            project.FindCodePath(files)
        );
        try
        {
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

            World world = services.Get<World>();
            PumpThreads(app, services, gems, world, terminal, restorePoint);

            // The world is saved while the gems are still whole, for a restart of this same project; they end as this
            // run does, last made first. No world is saved after an error that ends the process.
            bool isSameNext = !app.IsExiting && app.Project == project && !Log.HasFatalError;
            Log.Info($"Closing {project.Name} and {(app.IsExiting ? "exiting" : "restarting")}.");

            if (isSameNext)
                worldRestorePoint = world.StartSaveAsync();
        }
        finally
        {
            foreach (CodeLoadContext context in code.Values)
            {
                context.Unload();
            }
        }
    }

    // Runs the engine's threads until the run ends.
    // The render thread draws the newest frame that the game thread published, until the run ends, before the gems
    // do. The world starts on this thread while this thread is still the game thread. Then the game thread runs the
    // frames, and this thread, the platform thread, pumps the OS's events until the run ends. Then the game thread's
    // last frame finishes, and this thread is the game thread for what ends.
    private static void PumpThreads(
        App app,
        Services services,
        Gems gems,
        World world,
        ITerminal terminal,
        Task<Result<byte[]>>? worldRestorePoint
    )
    {
        Threads threads = services.Get<Threads>();
        FrameHandoff frames = services.Get<FrameHandoff>();
        EventCoordinator events = services.Get<EventCoordinator>();
        using Subscription renderThread = threads.Start(
            EngineThread.Render,
            () => PumpRendering(threads, frames, gems)
        );
        world.Start(worldRestorePoint?.WaitAsync(app.Lifetime), terminal.Progress, app.Lifetime);
        using Subscription gameThread = threads.Start(
            EngineThread.Game,
            () => PumpGame(app, threads, world, events, gems, frames)
        );

        // Each turn of the platform thread: what was posted to it, then the OS's events through the platform gem,
        // which waits for them. With no platform gem, it waits a short time for the run to end.
        while (!app.Lifetime.IsCancellationRequested)
        {
            threads.Pump(EngineThread.Platform);
            if (gems.Platform is { } platform)
                platform.Pump();
            else
                app.Lifetime.WaitHandle.WaitOne(_platformWait);
        }
    }

    // The frames of the game thread. Each frame, after what was posted to the thread: the world, then every gem's
    // hooks but Render with the fixed steps that the simulation owes, then the frame is published. It waits until the
    // render thread has taken the frame, so the next frame is worked out while this one draws, and the frames run at
    // the render thread's pace. Core's own steps are timed for whatever listens, and the gems' hooks are timed one by
    // one. Under --fail-on-error, the first error logged ends the run, and the exit code says so.
    private static void PumpGame(
        App app,
        Threads threads,
        World world,
        EventCoordinator events,
        Gems gems,
        FrameHandoff frames
    )
    {
        // The thread's real time, from its first frame: time begins with the first frame of the run, not with what was
        // loaded before it.
        Stopwatch clock = new();
        Frame? last = null;

        // What the simulation owes in fixed steps, and its time at the last step that was taken.
        double owedSec = 0;
        double fixedSec = 0;

        // When the last wait for the render thread ended, 0 before the first frame's: where a frame's work starts.
        long workStart = 0;
        while (threads.IsRunning(EngineThread.Game))
        {
            threads.Pump(EngineThread.Game);
            if (Log.HasFatalError)
                app.Exit();

            // The platform thread ends the game thread once it next wakes; until then no frame runs for an ended run.
            if (app.Lifetime.IsCancellationRequested)
                continue;

            long start = Metrics.StepDurations.Start();
            world.Pump();
            Metrics.StepDurations.RecordSince(start, new KeyValuePair<string, object?>(Metrics.StepTag, "World"));

            // The frame, with the time of the world as the world gives it.
            clock.Start();
            Frame frame = FrameClock.Next(last, clock.Elapsed.TotalSeconds, world.FrameTimeScale) with
            {
                IsPaused = world.IsTimeStill,
                Events = events.Take(),
            };
            last = frame;

            // The first frame's time is the load's before it, not a frame's.
            if (workStart != 0)
                Metrics.FrameDurations.Record(frame.AppDeltaSec);

            // The gems' hooks before Render. The fixed steps catch the simulation up with the frame. A fixed step sees
            // its own time and no messages.
            long hooksStart = Stopwatch.GetTimestamp();
            gems.Update(frame);
            owedSec += frame.SimDeltaSec;
            for (int step = 0; step < MaxFixedSteps && owedSec >= FixedStepSec; step++)
            {
                owedSec -= FixedStepSec;
                fixedSec += FixedStepSec;
                gems.FixedUpdate(
                    frame with
                    {
                        SimSec = fixedSec,
                        SimDeltaSec = FixedStepSec,
                        Events = FrameEvents.None,
                    }
                );
            }

            // What the simulation owes past the steps of a frame is dropped, so a slow frame does not make the next
            // frames slower still.
            if (owedSec >= FixedStepSec)
                owedSec = 0;

            gems.LateUpdate(frame);

            // The frame is published, also in a run where nothing draws the world. The one wait on the render thread
            // in a frame, so the game thread never runs more than a frame ahead of it; the render thread never waits
            // for this one.
            frames.Publish(frame.Index);
            Metrics.FrameWorkDurations.RecordSince(workStart == 0 ? hooksStart : workStart);
            frames.WaitUntilTaken(frame.Index);
            workStart = Stopwatch.GetTimestamp();
        }
    }

    // The frames of the render thread, each after what was posted to the thread, as fast as the GPU and the display
    // let it, never waiting for the game thread. A frame takes the newest published frame, schedules the gems' render
    // steps and presents the commands.
    private static void PumpRendering(Threads threads, FrameHandoff frames, Gems gems)
    {
        // The thread's own real time, from the first frame it draws.
        Stopwatch clock = new();
        Frame? last = null;
        while (threads.IsRunning(EngineThread.Render))
        {
            threads.Pump(EngineThread.Render);
            frames.Take();
            clock.Start();
            Frame frame = FrameClock.Next(last, clock.Elapsed.TotalSeconds, timeScale: 1);
            last = frame;
            if (frame.Index > 0)
                Metrics.RenderFrameDurations.Record(frame.AppDeltaSec);

            gems.Render(frame);
            frames.MarkDrawn();
        }
    }
}
