using Magic.CLI;
using Magic.Debugging;
using Magic.Development;
using Magic.Events;
using Magic.Files;
using Magic.Gem;
using Magic.Graphics;
using Magic.Projects;
using Magic.Setting;
using Magic.Threading;
using Magic.Utils;
using Magic.Worlds;

namespace Magic;

/// <summary>
/// One run of a project, all new: its app, its gems and its frames, until the run ends.
/// </summary>
internal static class Run
{
    // 60 fixed steps a second, and at most 4 in a frame.
    private const double FixedStepSec = 1.0 / 60;

    private const int MaxFixedSteps = 4;

    // How long the platform thread waits between checks for posted work, when no platform gem waits on the OS.
    private static readonly TimeSpan _platformWait = TimeSpan.FromMilliseconds(10);

    /// <summary>
    /// Runs the project that <paramref name="process"/> holds until the run ends: on an exit, a restart, another
    /// project or another mode.
    /// </summary>
    /// <remarks>
    /// The world starts from <paramref name="restorePoint"/>, the world as the last run saved it, or from the
    /// entry point of the project. At the end it holds the world as this run saved it when the next run is the same
    /// project again, else null.
    /// </remarks>
    public static void Play(
        AppProcess process,
        KeptSettings keptSettings,
        IFileSystem files,
        Folders folders,
        NativeLibraries natives,
        NativePlatform platform,
        ITerminal terminal,
        Assert assert,
        TimeProvider time,
        ref Task<Result<byte[]>>? restorePoint,
        Log log
    )
    {
        // The run's lifetime starts before the project is read, so a change of the project from here on ends this run.
        Task<Result<byte[]>>? saved = restorePoint;
        restorePoint = null;
        process.Start();
        if (process.Project is not { } project)
            return;

        log.Info($"Running {project.Name} in {(process.IsHeadless ? "headless" : "GUI")} mode.");

        // The project's code is a gem, made after the gems that the project lists. The code of the run outlives the
        // gems and the project's code that use it, so it unloads last.
        (List<RegisteredGem> registered, Dictionary<string, CodeLoadContext> code) = GemRegistry.Load(
            files,
            folders,
            natives,
            platform,
            CodeDependencies.Read,
            project.Gems,
            project.FindCodePath(files, folders),
            log
        );
        try
        {
            // The app is the run: it makes Core's parts and the gems, and ends them when it is disposed.
            using App app = new(process, keptSettings, files, folders, terminal, assert, time, log, registered);
            app.Settings.ReportUnknownKeys();
            Task.Run(app.AssetCache.Sweep).FireAndForget(log);

            // A run with a window needs a gem that provides the window.
            if (!process.IsHeadless && app.Window is null)
            {
                log.Warn(
                    "No gem that the project lists provides a window (IWindow), so the run is exiting. List one, or use --headless."
                );
                process.Exit();
            }

            PumpThreads(app, saved);

            // The world is saved while the gems are still whole, for a restart of this same project; they end as this
            // run does, last made first.
            bool isSameNext = IsNext(process, project, log);
            log.Info($"Closing {project.Name} and {(process.IsExiting ? "exiting" : "restarting")}.");

            if (isSameNext)
                restorePoint = app.World.StartSaveAsync();
        }
        finally
        {
            foreach (CodeLoadContext context in code.Values)
            {
                context.Unload();
            }
        }
    }

    /// <summary>
    /// Whether the next run is <paramref name="project"/> again, so that it takes up the world of this run.
    /// </summary>
    /// <remarks>
    /// After an error that ends the process, no run is next.
    /// </remarks>
    internal static bool IsNext(AppProcess process, Project project, Log log) =>
        !process.IsExiting && process.Project == project && !log.HasFatalError;

    // This thread is the game thread while the world starts, then the platform thread, which pumps the OS's events. It
    // is the game thread again for what ends, after the last frame of the game thread.
    private static void PumpThreads(App app, Task<Result<byte[]>>? restorePoint)
    {
        Threads threads = app.Threads;
        using Subscription renderThread = threads.Start(EngineThread.Render, () => PumpRendering(app));
        app.World.Start(restorePoint?.WaitAsync(app.Lifetime), app.Terminal.Progress, app.Lifetime);
        using Subscription gameThread = threads.Start(EngineThread.Game, () => PumpGame(app));

        // Each turn of the platform thread: what was posted to it, then the OS's events through the platform gem,
        // which waits for them. With no platform gem, it waits a short time for the run to end.
        while (!app.Lifetime.IsCancellationRequested)
        {
            threads.Pump(EngineThread.Platform);
            if (app.Gems.Platform is { } platform)
                platform.Pump();
            else
                app.Lifetime.WaitHandle.WaitOne(_platformWait);
        }
    }

    // Each frame waits until the render thread has taken it, so the next frame is worked out while this one draws, at
    // the render thread's pace. Under --fail-on-error, the first error logged ends the run.
    private static void PumpGame(App app)
    {
        Threads threads = app.Threads;
        World world = app.World;
        EventCoordinator events = app.Events;
        Gems gems = app.Gems;
        FrameHandoff frames = app.Frames;
        Metrics metrics = app.Metrics;
        TimeProvider time = app.Time;

        // When the first frame of the thread started. The thread's real time counts from it, so time begins with the
        // first frame of the run, not with what was loaded before it.
        long? firstFrameStart = null;
        Frame? last = null;

        // What the simulation owes in fixed steps, and its time at the last step that was taken.
        double owedSec = 0;
        double fixedSec = 0;

        // When the last wait for the render thread ended, 0 before the first frame's: where a frame's work starts.
        long workStart = 0;
        while (threads.IsRunning(EngineThread.Game))
        {
            threads.Pump(EngineThread.Game);
            if (app.Log.HasFatalError)
                app.Exit();

            // The platform thread ends the game thread once it next wakes; until then no frame runs for an ended run.
            if (app.Lifetime.IsCancellationRequested)
                continue;

            long start = metrics.StepDurations.Start(time);
            world.Pump();
            metrics.StepDurations.RecordSince(start, time, new KeyValuePair<string, object?>(Metrics.StepTag, "World"));

            // The frame, with the time of the world as the world gives it.
            firstFrameStart ??= time.GetTimestamp();
            double nowSec = time.GetElapsedTime(firstFrameStart.Value).TotalSeconds;
            Frame frame = FrameClock.Advance(last, nowSec, world.FrameTimeScale) with
            {
                IsPaused = world.IsTimeStill,
                Events = events.Take(),
            };
            last = frame;

            // The first frame's time is the load's before it, not a frame's.
            if (workStart != 0)
                metrics.FrameDurations.Record(frame.AppDeltaSec);

            // The fixed steps catch the simulation up with the frame. A fixed step sees its own time and no messages.
            long hooksStart = time.GetTimestamp();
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
            metrics.FrameWorkDurations.RecordSince(workStart == 0 ? hooksStart : workStart, time);
            frames.WaitUntilTaken(frame.Index);
            workStart = time.GetTimestamp();
        }
    }

    // The frames of the render thread, each after what was posted to the thread, as fast as the GPU and the display
    // let it, never waiting for the game thread. A frame takes the newest published frame, schedules the gems' render
    // steps and presents the commands.
    private static void PumpRendering(App app)
    {
        Threads threads = app.Threads;
        FrameHandoff frames = app.Frames;
        Gems gems = app.Gems;
        Metrics metrics = app.Metrics;
        TimeProvider time = app.Time;

        // When the first frame that the thread draws started. The thread's own real time counts from it.
        long? firstFrameStart = null;
        Frame? last = null;
        while (threads.IsRunning(EngineThread.Render))
        {
            threads.Pump(EngineThread.Render);
            frames.Take();
            firstFrameStart ??= time.GetTimestamp();
            double nowSec = time.GetElapsedTime(firstFrameStart.Value).TotalSeconds;
            Frame frame = FrameClock.Advance(last, nowSec, timeScale: 1);
            last = frame;
            if (frame.Index > 0)
                metrics.RenderFrameDurations.Record(frame.AppDeltaSec);

            gems.Render(frame);
            frames.MarkDrawn();
        }
    }
}
