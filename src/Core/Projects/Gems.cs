using System.Collections.Immutable;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Diagnostics.Metrics;
using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;
using Magic.Assets;
using Magic.CommandLine;
using Magic.Configuration;
using Magic.Debugging;
using Magic.Ecs;
using Magic.Events;
using Magic.Files;
using Magic.Graphics;
using Magic.Platform;
using Magic.Threading;
using Magic.Utils;
using Magic.Worlds;
using Microsoft.Extensions.DependencyInjection;

namespace Magic.Projects;

/// <summary>
/// The run's gems: makes the ones registered, in their order, as it is made, drives them through the frame, and ends
/// them as it is disposed. A gem that can't be made is logged, and the
/// others go on without it; one that throws in an update hook is logged and leaves those hooks, one that throws in
/// <c>Render</c> is a failure of the frame and is run again after a pause, and the frame goes on.
/// </summary>
internal sealed class Gems : Disposable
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
    /// Each <see cref="Hook"/>'s name, made once, as its metric's tag.
    /// </summary>
    private static readonly string[] _hookNames = Enum.GetNames<Hook>();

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

    private readonly App _app;

    private readonly World _world;

    private readonly RuntimeStates _states;

    private readonly EventCoordinator _events;

    private readonly Threads _threads;

    /// <summary>
    /// The game thread's real time, from its first frame.
    /// </summary>
    private readonly Stopwatch _clock = new();

    private readonly List<LoadedGem> _loaded = [];

    /// <summary>
    /// Each gem that started, in the order of the project's list, as <c>query gems</c> prints it.
    /// </summary>
    private readonly JsonArray _started = [];

    /// <summary>
    /// The debug views that the gems register, which the gems take as a service and the console shows.
    /// </summary>
    private readonly DebugViews _debugViews = new();

    private readonly Rendering _rendering;

    /// <summary>
    /// The frame every gem's Render records into, which the GPU provider presents. Render thread.
    /// </summary>
    private readonly RenderGraph _graph = new();

    /// <summary>
    /// The render thread's own real time, from the first frame it draws.
    /// </summary>
    private readonly Stopwatch _renderClock = new();

    /// <summary>
    /// Set by the render thread each time it starts a frame, for the game thread waiting to stay one frame ahead.
    /// </summary>
    private readonly AutoResetEvent _taken = new(initialState: false);

    /// <summary>
    /// The published frame that the render thread took for the frame it draws now. The render thread writes it, and
    /// the game thread reads it.
    /// </summary>
    private uint _takenFrame;

    /// <summary>
    /// The gem whose part is the GPU provider, which presents the frame; null when no gem provides one.
    /// </summary>
    private readonly LoadedGem? _gpuProvider;

    /// <summary>
    /// When the last wait for the render thread ended, 0 before the first frame's: where a frame's work starts.
    /// </summary>
    private long _frameStart;

    /// <summary>
    /// The game thread's last frame, whose clocks the next one goes on from.
    /// </summary>
    private Frame _frame;

    /// <summary>
    /// The simulation time the fixed steps have reached.
    /// </summary>
    private double _fixedSec;

    /// <summary>
    /// The simulation time the fixed steps still owe; dropped when it is more than <see cref="MaxFixedSteps"/> can run.
    /// </summary>
    private double _owedSec;

    /// <summary>
    /// The last frame the render thread drew, whose clocks the next one goes on from.
    /// </summary>
    private Frame _renderFrame;

    /// <summary>
    /// Registers the gems <paramref name="listed"/> with <paramref name="services"/>, their code with
    /// <paramref name="assemblies"/>, makes the gems through the provider built from those, and starts the render
    /// thread. What a gem brings is registered before it is made, so its constructor can find it: its folder of assets, its asset
    /// types and its code, which goes when it does. Then the gem is set up: the app's window for as long as it lasts
    /// when it provides one, the world's ECS, its settings, its runtime state, its place on the log when it is a sink, the asset types it
    /// reads and writes, and its part of the frame; and, once every gem is made, its hooks into domain loading, unless
    /// it can never render.
    /// </summary>
    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "Whatever a gem's constructor throws, it is logged and the gem is not made; the others go on."
    )]
    public Gems(
        ImmutableArray<string> listed,
        Assemblies assemblies,
        ServiceCollection services,
        App app,
        Settings settings,
        RuntimeStates states,
        IFileSystem files,
        AssetManager assets,
        World world,
        EventCoordinator events,
        Threads threads
    )
    {
        _app = app;
        _states = states;
        _world = world;
        _events = events;
        _threads = threads;
        _rendering = new Rendering(_debugViews);
        services.AddSingleton(_debugViews);
        services.AddSingleton<IRuntimeStateReader>(states);

        // The console's DebugViews.All and DebugViews.Shown.
        Track(states.Register(_debugViews));
        List<RegisteredGem> registered = GemRegistry.Register(assemblies, files, listed, services);

        // Never disposed, since its singletons are the gems, which Dispose ends.
        services.MakeReadOnly();
        IServiceProvider provider = services.BuildServiceProvider();

        // The console's own, which the host put among the services: it takes the commands of each part.
        ConsoleCommands commands = provider.GetRequiredService<ConsoleCommands>();

        // A constructor may load an asset of a type a gem made after it reads.
        assets.Expect(registered.SelectMany(gem => gem.PartTypes));

        // The console gets query gems, and the commands of each gem as it starts.
        commands.Add(this);
        foreach (RegisteredGem gem in registered)
        {
            if (gem.Resources is not null)
                assets.Register(gem.Resources);

            assets.Register(gem.Type.Assembly);
            Subscription code = Assemblies.Register(gem.Type.Assembly);
            IGem made;
            try
            {
                made = (IGem)provider.GetRequiredService(gem.Type);
            }
            catch (Exception ex)
            {
                // A missing service, a gem it needs that wasn't made, or a gem that can't start says why in the message;
                // anything else is a bug in the gem, and its stack says where.
                string why = ex is InvalidOperationException ? ex.Message : ex.ToString();
                Log.Error($"Gem {gem.Name} was not made: {why}");
                assets.Drop(gem.PartTypes);
                code.Dispose();
                continue;
            }

            LoadedGem loaded = new(
                made,
                [],
                gem.Name,
                [new Subscription(() => (made as IDisposable)?.Dispose()), code]
            );
            _loaded.Add(loaded);
            commands.Add(made);
            foreach (PropertyInfo property in gem.Parts)
            {
                if (property.GetValue(made) is not { } part)
                {
                    Log.Error($"Gem {gem.Name}'s part {property.Name} is null, so nothing it would do is set up.");
                    continue;
                }

                loaded.Parts.Add(part);

                // Set the part up, until the gem ends, as each thing it is.
                loaded.Ends.Add(assets.Register(part));

                // The part is an IWindow in any mode, but a headless run has no window.
                if (part is IWindow window && !_app.IsHeadlessRequested)
                {
                    _app.Window = window;

                    // The window is the gem's, which can't unload while the app holds it.
                    loaded.Ends.Add(new Subscription(() => _app.Window = null));
                }

                if (part is IPlatform platform)
                {
                    _app.Platform = platform;
                    loaded.Ends.Add(new Subscription(() => _app.Platform = null));
                }

                // A gem whose settings can't be listed still runs by them; only the console and tools can't reach them.
                if (part is ISettings partSettings)
                {
                    try
                    {
                        loaded.Ends.Add(settings.Register(partSettings));
                    }
                    catch (InvalidOperationException ex)
                    {
                        Log.Error($"Gem {gem.Name}'s settings can't be reached: {ex.Message}");
                    }
                }

                if (part is ILogSink sink)
                    loaded.Ends.Add(Log.Register(sink));

                // A part whose state can't be reached still runs; only the console can't reach it.
                if (part is IRuntimeState state)
                {
                    try
                    {
                        loaded.Ends.Add(_states.Register(state));
                    }
                    catch (InvalidOperationException ex)
                    {
                        Log.Error($"Gem {gem.Name}'s runtime state can't be reached: {ex.Message}");
                    }
                }

                commands.Add(part);

                if (part is IEcs ecs)
                    loaded.Ends.Add(_world.Register(ecs));

                if (part is ISaveSerializer serializer)
                    loaded.Ends.Add(_world.Register(serializer));

                if (part is IDebugUI debugUI)
                    loaded.Ends.Add(_world.Register(debugUI));

                if (part is IHookIntoWorldSave saving)
                    loaded.Ends.Add(_world.Register(saving));

                // A gem that makes what another makes, or closes a cycle, renders nothing; the others go on.
                try
                {
                    loaded.Ends.Add(_rendering.Register(part));
                }
                catch (InvalidOperationException ex)
                {
                    Log.Error($"Gem {gem.Name} renders nothing: {ex.Message}");
                }
            }

            // What a part reads was expected by its property's type, which can be a base of the part's class.
            assets.Drop(gem.PartTypes);

            string what = gem.Description.Length > 0 ? $": {gem.Description}" : string.Empty;
            Log.Info($"Gem {gem.Name} {gem.Version.ToString(3)} by {gem.Author} started{what}");
            _started.Add(
                new JsonObject
                {
                    ["name"] = gem.Name,
                    ["version"] = gem.Version.ToString(3),
                    ["author"] = gem.Author,
                    ["provides"] = new JsonArray([.. gem.Provides.Select(type => JsonValue.Create(type.Name))]),
                }
            );
        }

        // Once every gem renders, a gem that must take what no listed gem makes does not render until a gem that makes
        // it registers, so it holds no domain's loading back either.
        foreach (LoadedGem loaded in _loaded)
        {
            if (loaded.Parts.Exists(_rendering.HasMissingInput))
                continue;

            foreach (IHookIntoDomainLoading hooks in loaded.Parts.OfType<IHookIntoDomainLoading>())
            {
                loaded.Ends.Add(_world.Register(hooks));
            }
        }

        _gpuProvider = _loaded.Find(static gem => gem.Parts.OfType<IGraphicsApi>().Any());
        _graph.Gpu = _gpuProvider?.Parts.OfType<IGraphicsApi>().First();
        _graph.Rendering = _rendering;
        _threads.Start(EngineThread.Render, Render);
    }

    /// <summary>
    /// One frame: works out the clocks, runs every gem's hooks but
    /// Render in order with the fixed steps the simulation owes, and tells the world the frame is published. Then it waits
    /// until the render thread has taken this frame to draw it, so the next frame is worked out while this one draws, and
    /// the frames run at the render thread's pace. Time begins with the first frame, not with what was loaded before it.
    /// </summary>
    public void Pump()
    {
        // While the loading screen shows, no domain is open, and time runs as it is, so it moves however the world it
        // replaces was paused. Behind the full cover, the loading screen and the world that arrives stand still until
        // the cover starts to fade into them.
        bool isLoadingScreen = _world.IsLoading && _world.Domains.IsEmpty;
        bool isPaused = _world.CoverOpacity >= 1 || (_world.IsPaused && !isLoadingScreen);
        float timeScale = isLoadingScreen ? 1 : _world.TimeScale;
        Frame frame = CreateFrame(_clock, _frame, isPaused ? 0 : timeScale) with
        {
            IsPaused = isPaused,
            Events = _events.Take(),
        };
        _frame = frame;

        // The first frame's time is the load's before it, not a frame's.
        if (_frameStart != 0)
            _frameDuration.Record(frame.AppDeltaSec);

        long hooksStart = Stopwatch.GetTimestamp();
        RunHook(Hook.Update, frame);

        // The fixed steps catch the simulation up with the frame, at most MaxFixedSteps of them, and what is owed past
        // those is dropped. A fixed step sees its own time and no messages.
        _owedSec += frame.SimDeltaSec;
        for (int step = 0; step < MaxFixedSteps && _owedSec >= FixedStepSec; step++)
        {
            _owedSec -= FixedStepSec;
            _fixedSec += FixedStepSec;
            RunHook(
                Hook.FixedUpdate,
                frame with
                {
                    SimSec = _fixedSec,
                    SimDeltaSec = FixedStepSec,
                    Events = FrameEvents.None,
                }
            );
        }

        if (_owedSec >= FixedStepSec)
            _owedSec = 0;

        RunHook(Hook.LateUpdate, frame);
        _world.PublishedFrame = frame.Index;
        _frameWorkDuration.RecordSince(_frameStart == 0 ? hooksStart : _frameStart);

        // The one wait on the render thread in a frame, so the game thread never runs more than a frame ahead of it; the
        // render thread never waits for this one. The wait ends when a render frame starts with this frame, not when one
        // ends: the game thread then has the whole render frame for its next frame. A wait for the end of a render frame
        // publishes the next frame after the render thread took the old one again, so each frame draws two times.
        while (Volatile.Read(ref _takenFrame) < frame.Index)
        {
            _taken.WaitOne();
        }

        _frameStart = Stopwatch.GetTimestamp();
    }

    /// <summary>
    /// Each gem that started, in the order of the project's list, as <c>query gems</c> prints it.
    /// </summary>
    [ConsoleQuery("gems", "Prints each gem that the run started, with its version, its author and what it provides")]
    public JsonObject DescribeGems() => new() { ["gems"] = _started.DeepClone() };

    /// <summary>
    /// Stops the render thread, then ends the gems on this one, which is the render thread from then on, last made first,
    /// so no gem outlives one it was made after.
    /// </summary>
    protected override void Dispose(bool disposing)
    {
        if (IsDisposed)
            return;

        _threads.Stop(EngineThread.Render);
        _taken.Dispose();
        for (int i = _loaded.Count - 1; i >= 0; i--)
        {
            Log.Info($"Unloading {_loaded[i].Name}.");
            _loaded[i].Ends.Dispose();
        }

        _loaded.Clear();
        base.Dispose(disposing);
    }

    /// <summary>
    /// The frame after <paramref name="last"/> on <paramref name="clock"/>, which starts with the first one. The simulation
    /// moves by the real time since <paramref name="last"/>, times <paramref name="timeScale"/>.
    /// </summary>
    private static Frame CreateFrame(Stopwatch clock, in Frame last, float timeScale)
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

    /// <summary>
    /// Calls <paramref name="hook"/> on <paramref name="gem"/>, timed, unless it left the frame; it leaves the frame if it
    /// throws. Present is the GPU provider's alone.
    /// </summary>
    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "Whatever a gem throws, it is logged and the gem leaves the frame; the others go on."
    )]
    private void RunHook(Hook hook, in Frame frame, LoadedGem gem)
    {
        if (gem.HasFailed)
            return;

        long start = Metrics.HookDurations.Start();
        try
        {
            switch (hook)
            {
                case Hook.Update:
                    gem.Instance.Update(in frame);
                    break;
                case Hook.FixedUpdate:
                    gem.Instance.FixedUpdate(in frame);
                    break;
                case Hook.LateUpdate:
                    gem.Instance.LateUpdate(in frame);
                    break;
                case Hook.Present:
                    _graph.Gpu?.Present(_graph.Finish());
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(hook), hook, "There is no such hook.");
            }
        }
        catch (Exception ex)
        {
            Log.Error($"Gem {gem.Name} failed in {hook} and stops running: {ex}");
            gem.HasFailed = true;
        }

        Metrics.HookDurations.RecordSince(
            start,
            new KeyValuePair<string, object?>(Metrics.GemNameTag, gem.Name),
            new KeyValuePair<string, object?>(Metrics.HookTag, _hookNames[(int)hook])
        );
    }

    /// <summary>
    /// One frame of the render thread, which runs them as fast as the GPU and the display let it, never waiting for the
    /// game thread: every gem's Render into the frame's graph, then the GPU provider's Present of it. It tells the world
    /// which published frame it drew at least, the gems taking what was published when it began or newer. It wakes the
    /// game thread at its start, if that waits for this frame to be taken. A render frame has no messages.
    /// </summary>
    private void Render()
    {
        uint published = _world.PublishedFrame;
        Volatile.Write(ref _takenFrame, published);
        _taken.Set();
        Frame frame = CreateFrame(_renderClock, _renderFrame, timeScale: 1);
        _renderFrame = frame;
        if (frame.Index > 0)
            _renderFrameDuration.Record(frame.AppDeltaSec);

        _rendering.Pump(frame, _graph);
        if (_gpuProvider is not null)
            RunHook(Hook.Present, frame, _gpuProvider);

        // Without a GPU provider, nothing presents what the gems recorded, so it goes.
        _graph.Finish();
        _world.DrawnFrame = published;
    }

    /// <summary>
    /// Calls <paramref name="hook"/> on every gem still in the frame, in the order they were made.
    /// </summary>
    private void RunHook(Hook hook, in Frame frame)
    {
        foreach (LoadedGem gem in _loaded)
        {
            RunHook(hook, frame, gem);
        }
    }

    /// <summary>
    /// A hook of the frame's: <see cref="IGem"/>'s, and Present, which is the GPU provider's alone.
    /// </summary>
    private enum Hook : byte
    {
        Update,
        FixedUpdate,
        LateUpdate,
        Present,
    }

    /// <summary>
    /// A gem as made, and what ends with it, last added first: its subscriptions (its place on the log when it is a
    /// sink, the asset types it reads, the hooks it joined), then the gem itself, then its load context, which frees its
    /// assemblies once nothing refers to the gem. Its parts are what it exports, which Core sets up; the gem itself has
    /// only its hooks.
    /// </summary>
    private sealed record LoadedGem(IGem Instance, List<object> Parts, string Name, Subscriptions Ends)
    {
        /// <summary>
        /// Whether the gem threw in a hook, so it no longer runs: it is still ended with the others.
        /// </summary>
        public bool HasFailed { get; set; }
    }
}
