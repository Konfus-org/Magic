using Magic.Debugging;
using Magic.Events;
using Magic.Gem;
using Magic.Graphics;
using Magic.Media;
using Magic.Projects;
using Magic.Threading;
using Magic.Utils;
using Magic.Worlds;

namespace Magic;

/// <summary>
/// One run of a project, all new: its services, its gems and its frames. Dispose it to end the gems.
/// </summary>
internal sealed class ProjectRun : Disposable
{
    // 60 fixed steps a second, and at most 4 in a frame.
    private const double FixedStepSec = 1.0 / 60;

    private const int MaxFixedSteps = 4;

    // How long the platform thread waits between its turns when no platform gem waits on the OS.
    private static readonly TimeSpan _platformWait = TimeSpan.FromMilliseconds(10);

    private readonly App _app;

    private readonly Project _project;

    private readonly Threads _threads;

    private readonly World _world;

    private readonly EventCoordinator _events;

    private readonly FrameHandoff _frames;

    private readonly Metrics _metrics;

    public ProjectRun(App app, Project project)
    {
        _app = app;
        _project = project;
        // The code is tracked first, so it unloads last: after the gems that use it.
        GemCode code = Track(app.Host.LoadGems(project, app.Log));
        Services = CreateServices(app);
        Gems = Track(new Gems(code.Gems, Services));

        _threads = Services.Get<Threads>();
        _world = Services.Get<World>();
        _events = Services.Get<EventCoordinator>();
        _frames = Services.Get<FrameHandoff>();
        _metrics = Services.Get<Metrics>();
    }

    public Services Services { get; }

    public Gems Gems { get; }

    /// <summary>
    /// Plays the project until the run ends. The world starts as the last run saved it, or from the entry point of
    /// the project.
    /// </summary>
    public void Play()
    {
        _app.Settings.ReportUnknownKeys();
        Task.Run(Services.Get<AssetCache>().Sweep).FireAndForget(_app.Log);
        ExitIfNoWindow();

        PumpThreads();

        SaveWorldForNextRun();
    }

    // What outlasts a run joins its services here. Each other service is a part of Core or of a gem, made new for
    // the run.
    private static Services CreateServices(App app)
    {
        Services services = new();
        services.Add(app);
        services.Add(app.Settings);
        services.Add(app.Files);
        services.Add(app.Folders);
        services.Add(app.Terminal);
        services.Add(app.Time);
        services.Add(app.Log);
        services.Add(app.Assert);

        return services;
    }

    private void ExitIfNoWindow()
    {
        if (_app.IsHeadless || _app.Window is not null)
            return;

        _app.Log.Warn(
            "No gem that the project lists provides a window (IWindow), so the run is exiting. List one, or use --headless."
        );
        _app.Exit();
    }

    // The calling thread is the game thread while the world starts, then the platform thread. It is the game thread
    // again for what ends, after the last frame of the game thread.
    private void PumpThreads()
    {
        Task<Result<byte[]>>? savedWorld = _app.SavedWorld;
        _app.SavedWorld = null;

        using Subscription renderThread = _threads.Start(EngineThread.Render, PumpRenderThread);
        _world.Start(savedWorld?.WaitAsync(_app.Lifetime), _app.Terminal.Progress, _app.Lifetime);
        using Subscription gameThread = _threads.Start(EngineThread.Game, PumpGameThread);

        PumpPlatformThread();
    }

    // Each turn: what was posted to the thread, then the events of the OS, which the platform gem waits for.
    private void PumpPlatformThread()
    {
        while (!_app.Lifetime.IsCancellationRequested)
        {
            _threads.Pump(EngineThread.Platform);
            if (Gems.Platform is { } platform)
                platform.Pump();
            else
                _app.Lifetime.WaitHandle.WaitOne(_platformWait);
        }
    }

    // Each frame waits until the render thread has taken it. So the next frame is worked out while this one draws,
    // and the game thread never runs more than one frame ahead.
    private void PumpGameThread()
    {
        FrameClock clock = new(_app.Time);
        double owedSec = 0;
        double fixedSec = 0;

        // When the work of the frame started: the end of the last wait for the render thread.
        long? workStart = null;
        while (_threads.IsRunning(EngineThread.Game))
        {
            _threads.Pump(EngineThread.Game);

            // Under --fail-on-error, the first error ends the run.
            if (_app.Log.HasFatalError)
                _app.Exit();

            // The platform thread ends this thread when it next wakes. Until then, an ended run gets no frame.
            if (_app.Lifetime.IsCancellationRequested)
                continue;

            PumpWorld();
            Frame frame = clock.Advance(_world.FrameTimeScale) with
            {
                IsPaused = _world.IsTimeStill,
                Events = _events.Take(),
            };

            // The time before the first frame is the load's, not a frame's.
            if (frame.Index > 0)
                _metrics.FrameDurations.Record(frame.AppDeltaSec);

            workStart ??= _app.Time.GetTimestamp();
            Gems.Update(frame);
            RunFixedSteps(frame, ref owedSec, ref fixedSec);
            Gems.LateUpdate(frame);
            _frames.Publish(frame.Index);
            _metrics.FrameWorkDurations.RecordSince(workStart.Value, _app.Time);

            _frames.WaitUntilTaken(frame.Index);
            workStart = _app.Time.GetTimestamp();
        }
    }

    private void PumpWorld()
    {
        long start = _metrics.StepDurations.Start(_app.Time);
        _world.Pump();
        _metrics.StepDurations.RecordSince(
            start,
            _app.Time,
            new KeyValuePair<string, object?>(Metrics.StepTag, "World")
        );
    }

    // The fixed steps catch the simulation up with the frame. A fixed step sees its own time and no events.
    private void RunFixedSteps(in Frame frame, ref double owedSec, ref double fixedSec)
    {
        owedSec += frame.SimDeltaSec;
        for (int step = 0; step < MaxFixedSteps && owedSec >= FixedStepSec; step++)
        {
            owedSec -= FixedStepSec;
            fixedSec += FixedStepSec;
            Gems.FixedUpdate(frame with { SimSec = fixedSec, SimDeltaSec = FixedStepSec, Events = FrameEvents.None });
        }

        // What is still owed is dropped, so a slow frame does not make the next frames slower still.
        if (owedSec >= FixedStepSec)
            owedSec = 0;
    }

    // The render thread never waits for the game thread: each frame draws the newest frame that was published.
    private void PumpRenderThread()
    {
        FrameClock clock = new(_app.Time);
        while (_threads.IsRunning(EngineThread.Render))
        {
            _threads.Pump(EngineThread.Render);
            _frames.Take();

            Frame frame = clock.Advance(timeScale: 1);
            if (frame.Index > 0)
                _metrics.RenderFrameDurations.Record(frame.AppDeltaSec);

            Gems.Render(frame);
            _frames.MarkDrawn();
        }
    }

    // The world is saved while the gems are still whole, when the next run is the same project.
    private void SaveWorldForNextRun()
    {
        bool isSameNext = _app.IsNext(_project);
        _app.Log.Info($"Closing {_project.Name} and {(_app.IsExiting ? "exiting" : "restarting")}.");

        if (isSameNext)
            _app.SavedWorld = _world.StartSaveAsync();
    }
}
