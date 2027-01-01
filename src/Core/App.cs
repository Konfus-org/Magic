using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using Magic.CLI;
using Magic.CLI.BuiltIn;
using Magic.Debugging;
using Magic.Development;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Events;
using Magic.Files;
using Magic.Gem;
using Magic.Graphics;
using Magic.Graphics.Api;
using Magic.Graphics.Gpu;
using Magic.Graphics.Graph;
using Magic.Graphics.Output;
using Magic.Graphics.Shaders;
using Magic.Graphics.Steps;
using Magic.Graphics.Views;
using Magic.Graphics.Worlds;
using Magic.Input;
using Magic.Media;
using Magic.Media.Pipeline;
using Magic.Platform;
using Magic.Projects;
using Magic.Scripting;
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
    // The name of the gem that Core is to a run.
    internal const string CoreName = "Core";

    // 60 fixed steps a second, and at most 4 in a frame.
    private const double FixedStepSec = 1.0 / 60;

    private const int MaxFixedSteps = 4;

    private readonly GemLoader _gemLoader;

    private readonly TimeProvider _time;

    private readonly Log _log;

    private readonly Settings _settings;

    private readonly Commands _commands;

    private readonly ITerminal _terminal;

    // Canceled when the run ends. Each run gets a new one.
    private CancellationTokenSource _lifetime;

    // The owner asks for a restart from its own thread, while the game thread can be making the next run's lifetime.
    private readonly Lock _lifetimeLock = new();

    // Canceled when the process exits: after Exit, once no Critical is open. That also ends the Lifetime of each run.
    private readonly CancellationTokenSource _exiting;

    // Each open Critical, written whole. With _isExitAsked, under _criticalLock.
    private ImmutableArray<Critical> _critical = [];

    private bool _isExitAsked;

    private readonly Lock _criticalLock = new();

    // After Exit, fires at the next time limit of an open Critical.
    private readonly ITimer _criticalLimit;

    // True when the command line had an answer to print, such as the help.
    private readonly bool _isCommandLineAnswered;

    internal App(string[] commandLine, AppContext context)
    {
        _gemLoader = new GemLoader(context.Files, context.Folders, context.Gems);
        _time = context.Time;
        _log = new Log(_time);

        // The format of Core's own types, for what outlasts a run. A run makes its own, with the types of its gems.
        JsonFormat coreJson = new([JsonTypes.Default], new HandleRecords());
        _settings = new Settings(this, context.Files, context.Folders, coreJson, context.IsDebug, _log);
        _commands = new Commands(context.Files, coreJson, _log);

        // An exit ends the lifetime of each run.
        _exiting = Track(new CancellationTokenSource());
        _lifetime = CancellationTokenSource.CreateLinkedTokenSource(_exiting.Token);
        Track(() => _lifetime.Dispose());
        _criticalLimit = Track(
            _time.CreateTimer(
                _ => WaitForCriticalCompletionOrTimeout(),
                null,
                Timeout.InfiniteTimeSpan,
                Timeout.InfiniteTimeSpan
            )
        );

        // The terminal is tracked last, so it ends first.
        _terminal = context.Terminal ?? new Terminal(this, _log);
        Track(() => (_terminal as IDisposable)?.Dispose());

        // What outlasts a run. Each other service is a part of Core or of a gem, which a run adds and takes away.
        Track(Services.Add(this));
        Track(Services.Add(_time));
        Track(Services.Add(_log));
        Track(Services.Add(new Assert(context.Folders, _time, _log)));
        Track(Services.Add(context.Files));
        Track(Services.Add(context.Folders));
        Track(Services.Add(_settings));
        Track(Services.Add(_commands));
        Track(Services.Add(_terminal));

        // The command line that the process starts with runs as the CLI runs a line: open and a project, with the
        // options that say how the process runs.
        Track(_commands.Register(CoreName, BuiltInCommands.CreateForApp(this, context.Files, coreJson)));
        _log.Verbose($"Command line args: {string.Join(", ", commandLine)}");
        Result<string> answer = _commands.Run(commandLine);
        if (!answer.Ok)
            _log.Error($"The command line was not run: {answer.Error}");
        else if (answer.Value.Length > 0)
            _terminal.WriteResult(answer.Value);

        _isCommandLineAnswered = answer is { Ok: true, Value.Length: > 0 };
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

            // The first project ends no run: there is none before it.
            bool hasRun = field is not null;
            field = value;
            if (hasRun)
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
            if (Project is not null)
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

    // What outlasts a run, and during a run also each part of Core and of a gem.
    internal Services Services { get; } = new();

    // True after the exit: the process ends when the run ends.
    private bool IsExiting => _exiting.IsCancellationRequested;

    // Core's renderer of the world. It comes after the gems, because one of them provides the GPU. Without a GPU, a
    // run does not make it.
    public static void RegisterRendering(GemRegistration gem) =>
        gem.Provides(static services =>
            {
                RenderGraph graph = services.Get<RenderGraph>();
                GpuResources gpu = new(
                    services.Get<IGraphicsApi>(),
                    services.Get<Threads>(),
                    graph,
                    services.Get<Metrics>()
                );
                graph.Gpu = gpu;

                return gpu;
            })
            .Provides(static services => new GpuMeshes(
                services.Get<Assets>(),
                services.Get<GpuResources>(),
                services.Get<RenderGraph>(),
                services.Find<IExtraGeometry>(),
                services.Get<Log>()
            ))
            .Provides(static services => new GpuTextures(
                services.Get<Assets>(),
                services.Get<GpuResources>(),
                services.Get<TextureSettings>(),
                services.Get<Log>()
            ))
            .Provides(static services => new GpuFailures(
                services.Get<GpuResources>(),
                services.Get<RenderGraph>(),
                services.Get<Log>()
            ))
            .Provides(static services => new GpuMaterials(
                services.Get<Assets>(),
                services.Get<GpuResources>(),
                services.Get<RenderGraph>(),
                services.Get<IShaderCompiler>(),
                services.Get<GpuTextures>(),
                services.Get<GpuFailures>(),
                services.Get<Log>()
            ))
            .Provides(static services => new Cover(
                services.Get<World>(),
                services.Get<FrameHandoff>(),
                services.Get<Threads>(),
                services.Get<App>(),
                services.Get<OutputSettings>(),
                services.Get<TimeProvider>()
            ))
            .Provides(static services => new Rendering(
                services.Get<Assets>(),
                services.Get<World>(),
                services.Get<FrameHandoff>(),
                services.Get<Cover>(),
                services.Get<GpuResources>(),
                services.Get<GpuMeshes>(),
                services.Get<GpuTextures>(),
                services.Get<GpuMaterials>(),
                services.Get<GpuFailures>(),
                services.Get<ViewSettings>(),
                services.Get<UpscalingSettings>(),
                services.Get<OutputSettings>(),
                services.Get<Log>()
            ))
            // The world goes to the render thread after the late hooks of the gems, which are made before this one.
            .LateUpdate(static services => services.Get<Rendering>().Publish)
            // The screenshots come before the end of the frame, which starts the hold of the window that they ask for.
            .LateUpdate(static services => services.Get<Screenshots>().CaptureAsked)
            .Render<Screenshots, ShownView>(static part => part.AppendToCapture)
            .Render<Screenshots>(static part => part.FinalizeCapture)
            .Render<Rendering>(static part => part.RenderEnd)
            .Render<Rendering, GpuWorld>(static part => part.RenderWorld)
            .Render<Rendering, ViewsInputs, RenderViews>(
                static part => part.RenderViewList,
                static inputs => new(inputs.Get<GpuWorld>(), inputs.Find<CaptureViews>())
            )
            .Render<Rendering, ViewInputs, RenderView>(
                static part => part.RenderViewDepth,
                static inputs => new(inputs.Get<RenderViews>(), inputs.Get<GpuWorld>(), inputs.Find<TemporalJitter>())
            )
            .Render<Rendering, GpuWorld>(static part => part.RenderStart)
            .Render<Rendering, ShowInputs, ShownView>(
                static part => part.RenderShow,
                static inputs => new(inputs.Get<RenderViews>(), inputs.Get<RenderView>(), inputs.Get<Picture>())
            )
            .DebugView(static services => services.Get<Rendering>().DepthView);

    /// <summary>
    /// Ends the run and then the process.
    /// </summary>
    /// <remarks>
    /// While a <see cref="Critical"/> is open, the exit waits until the last one ends or passes its time limit.
    /// </remarks>
    public void Exit()
    {
        lock (_criticalLock)
        {
            if (_critical.Length > 0 && !_isExitAsked)
            {
                _log.Info(
                    $"Exits when {string.Join(" and ", _critical.Select(critical => critical.Name))} finishes.",
                    onScreen: true
                );
            }

            _isExitAsked = true;
        }

        WaitForCriticalCompletionOrTimeout();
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

    /// <summary>
    /// Ends the process at once with code 0, as <paramref name="asker"/> asks: the run does not end, so no gem is
    /// disposed and nothing is saved.
    /// </summary>
    public void ExitNow(string asker)
    {
        _log.Info($"Exiting immediately with code 0, as {asker} asks.");
        Environment.Exit(0);
    }

    // One frame of the render thread: the render steps record the GPU work of the frame, and the GPU gets it.
    internal static void Render(in Frame frame, RenderSteps steps, RenderGraph graph, Screenshots screenshots)
    {
        steps.Run(frame, graph, screenshots.DrawnView);
        graph.Gpu?.Present(graph.Finish());

        // The frame of a paused step does not ask for what that step needs, so it must not count against it.
        if (!steps.HasPausedStep)
            graph.Gpu?.DestroyUnused();
    }

    // A Critical starts: an exit waits for it, up to its limit from now.
    internal void StartCritical(Critical critical)
    {
        critical.StartedTimestamp = _time.GetTimestamp();
        lock (_criticalLock)
        {
            _critical = _critical.Add(critical);
        }

        WaitForCriticalCompletionOrTimeout();
    }

    // A Critical ends: the exit that waits for it goes on once no other is open.
    internal void EndCritical(Critical critical)
    {
        lock (_criticalLock)
        {
            _critical = _critical.Remove(critical);
        }

        WaitForCriticalCompletionOrTimeout();
    }

    // Plays the project, each run all new, until the process exits. A restart, another project or another mode ends
    // a run, and the next run starts.
    internal int Run()
    {
        // A command line that opened nothing and answered nothing, such as one with options alone, is a mistake.
        if (Project is null && _log.ErrorCount == 0 && !_isCommandLineAnswered)
        {
            _log.Error(
                "The command line has no command; open a project with 'Magic open <project>', or see 'Magic --help'."
            );
        }

        // The world of the last run as bytes, which a reload of the same project starts from. It stays in memory.
        Task<Result<byte[]>>? worldBytes = null;

        while (true)
        {
            if (FindExitCode() is { } code)
                return code;

            if (Project is not { } project)
                continue;

            _log.Info($"Running {project.Name} in {(IsHeadless ? "headless" : "GUI")} mode.");

            // The code is loaded first, so it unloads last: after the gems that use it.
            using LoadedGems loaded = _gemLoader.Load(project, _log);
            using StartedGems started = Start(loaded);
            Play(started, worldBytes);

            // A reload is the same project again: its next run takes up the world of this run, which is copied
            // while the gems are still whole. An exit, another project or an error that ends the process keeps
            // nothing.
            bool isReloading = !IsExiting && Project == project && !_log.HasFatalError;
            _log.Info($"Closing {project.Name} and {(IsExiting ? "exiting" : "restarting")}.");
            worldBytes = isReloading ? Services.Get<World>().SerializeNowAsync() : null;

            // The next run gets a new lifetime. It is already canceled if the process exits.
            lock (_lifetimeLock)
            {
                _lifetime.Dispose();
                _lifetime = CancellationTokenSource.CreateLinkedTokenSource(_exiting.Token);
            }
        }
    }

    // Starts the gems of a run. Each gem registers with the run first. Then each part is made, with the parts of
    // Core that the registrations of a gem go to.
    internal StartedGems Start(IReadOnlyList<LoadedGem> gems)
    {
        GemRegistry registry = new(Services, _settings, this, _log);
        (LoadedGem core, LoadedGem cli, LoadedGem rendering) = RegisterCoreGems(registry);
        List<LoadedGem> registered = [.. gems.Where(registry.Register)];
        registry.RegisterStandIns(
            CreateCoreGem(
                CoreName,
                "Core's stand-ins for the parts of a platform gem and for the ECS.",
                RegisterStandIns
            )
        );

        // The JSON format of the run reads the types of each gem and never changes, so what it is made from joins the
        // services here: after the last gem, and before the first part that reads a file.
        registry.EndWithRun(
            Services.Add(
                new JsonContexts([.. registry.Gems.SelectMany(static gem => gem.Registration.Contexts).Distinct()])
            )
        );

        StartedGems started = new(
            registry,
            core,
            registered,
            cli,
            rendering,
            Services,
            _settings,
            _commands,
            Services.Get<Assets>(),
            Services.Get<ComponentTypes>(),
            Services.Get<ScriptTypes>(),
            Services.Get<DebugViews>(),
            Services.Get<RenderSteps>(),
            Project,
            _log
        );

        // The world is made with the gems, as it takes the ECS of one of them, so it gets their hooks here.
        World world = Services.Get<World>();
        world.SaveHooks = started.SaveHooks;
        world.LoadingHooks = started.LoadingHooks;

        return started;
    }

    // Core is three gems to a run. They register before the gems of the project, so a gem that provides what one of
    // them provides is refused. The run starts them in another order: Core, the gems, the CLI, then the renderer.
    private static (LoadedGem Core, LoadedGem Cli, LoadedGem Rendering) RegisterCoreGems(GemRegistry registry)
    {
        LoadedGem core = CreateCoreGem(CoreName, "The engine itself.", RegisterCore);
        LoadedGem cli = CreateCoreGem(
            Commands.CliName,
            "The commands of Core's features, and what runs each typed line.",
            BuiltInCommands.Register
        );
        LoadedGem rendering = CreateCoreGem(Rendering.Name, "Core's renderer of the world.", Rendering.Register);
        registry.Register(core);
        registry.Register(cli);
        registry.Register(rendering);

        return (core, cli, rendering);
    }

    // One of the gems that Core is to a run, made new for each run.
    private static LoadedGem CreateCoreGem(string name, string description, Action<GemRegistration> register) =>
        new(
            name,
            "Magic",
            description,
            typeof(App).Assembly.GetName().Version ?? new Version(1, 0, 0),
            GemRegistration.Create(name, register),
            [],
            null
        );

    // A part is made when another part first takes it, or else in the order of this list. So each part is below
    // the parts that it takes.
    private static void RegisterCore(GemRegistration gem) =>
        // The loggers get the lines from before they are made, so their place in the list changes nothing.
        gem.Provides(static services => new FileLogger(
                services.Get<LogFileSettings>(),
                services.Get<IFileSystem>(),
                FileLogger.GetPathOfProcess(services.Get<Folders>()),
                services.Get<Log>()
            ))
            .Provides(static _ => new DebuggerLogger())
            // The metrics and their sampler are the first of the other parts, so that the sampler listens before an
            // importer or the world loads.
            .Provides(static _ => new Metrics())
            .Provides(static services => new MetricsSampler(
                services.Get<Metrics>(),
                services.Get<TimeProvider>(),
                services.Get<Log>()
            ))
            // The threads, and what moves data between them.
            .Provides(static services => new Threads(services.Get<Log>()))
            .Provides(static _ => new EventCoordinator())
            .Provides(static services => new FrameHandoff(services.Get<Threads>()))
            // The types and values that a file can name, then the JSON format that reads them.
            .Provides(static _ => new HandleRecords())
            .Provides(static _ => new ComponentTypes())
            .Provides(static _ => new ScriptTypes())
            .Provides(static _ => new TagNames())
            .Provides(static services => new MaterialSets(services.Get<TimeProvider>()))
            .Provides(static _ => new ScriptValueSets())
            .Provides(static services => new JsonFormat(
                services.Get<JsonContexts>().All,
                services.Get<HandleRecords>(),
                new ComponentJsonConverter(services.Get<ComponentTypes>()),
                new EntityComponentCollectionJsonConverter(),
                new ComponentTypeListJsonConverter(services.Get<ComponentTypes>()),
                new MaterialSetJsonConverter(services.Get<MaterialSets>()),
                new ScriptContainerJsonConverter(services.Get<ScriptValueSets>())
            ))
            .Provides(static services => new AssetCache(
                services.Get<IFileSystem>(),
                services.Get<Folders>(),
                services.Get<App>(),
                services.Get<TimeProvider>(),
                services.Get<Log>()
            ))
            .Provides(services => new Assets(
                services.Get<IFileSystem>(),
                services.Get<Folders>(),
                services.Get<JsonFormat>(),
                services.Get<HandleRecords>(),
                services.Get<AssetCache>(),
                services.Get<EventCoordinator>(),
                services.Get<Metrics>(),
                services.Get<App>(),
                gem.AssetTypes,
                services.Get<TimeProvider>(),
                services.Get<Log>()
            ))
            // The world is made from the ECS and the save serializer that the gems provide, so a part that takes the
            // world is made after them.
            .Provides(static services => new World(
                services.Get<Assets>(),
                services.Get<EventCoordinator>(),
                services.Get<Threads>(),
                services.Get<App>(),
                services.Get<Metrics>(),
                services.Get<MaterialSets>(),
                services.Get<ScriptValueSets>(),
                services.Get<JsonFormat>(),
                services.Get<IEcs>(),
                services.Find<ISaveSerializer>(),
                services.Get<TimeProvider>(),
                services.Get<Log>()
            ))
            // What a gem records its drawing into, also in a run with no GPU.
            .Provides(static services => new RenderState(services.Get<Log>()))
            .Provides(static services => new RenderGraph(services.Get<RenderState>(), services.Get<Log>()))
            .Provides(static services => new RenderSteps(
                services.Get<RenderState>(),
                services.Get<Metrics>(),
                services.Get<TimeProvider>()
            ))
            .Provides(static services => new DebugViews(services.Get<Log>()))
            .Provides(static services => new Screenshots(
                services.Get<IFileSystem>(),
                services.Get<EventCoordinator>(),
                services.Get<RenderGraph>(),
                services.Get<DebugViews>(),
                services.Get<Assets>(),
                services.Get<Log>()
            ))
            .Component(JsonTypes.Default.Ambiance)
            .Component(JsonTypes.Default.Camera)
            .Component(JsonTypes.Default.Contacts)
            .Component(JsonTypes.Default.DirectionalLight)
            .Component(JsonTypes.Default.Owner)
            .Component(JsonTypes.Default.Physics)
            .Component(JsonTypes.Default.PointLight)
            .Component(JsonTypes.Default.PostProcess)
            .Component(JsonTypes.Default.RectLight)
            .Component(JsonTypes.Default.Reflection)
            .Component(JsonTypes.Default.Renderer)
            .Component(JsonTypes.Default.ScriptContainer)
            .Component(JsonTypes.Default.Sky)
            .Component(JsonTypes.Default.Sound)
            .Component(JsonTypes.Default.SpawnedPart)
            .Component(JsonTypes.Default.SpotLight)
            .Component(JsonTypes.Default.Tags)
            .Component(JsonTypes.Default.Transform)
            .Component(JsonTypes.Default.Volume)
            .Asset<Audio>()
            .Asset<Component>()
            .Asset<Curve>()
            .Provides(static services => new JsonAssetFile<Curve>(services.Get<JsonFormat>(), ".curve"))
            .Asset<Domain>()
            .Asset<Font>()
            .Asset<Icon>()
            .Provides(static services => new JsonAssetFile<Icon>(services.Get<JsonFormat>(), ".icon"))
            .Asset<Material>()
            .Provides(static services => new JsonAssetFile<Material>(services.Get<JsonFormat>(), ".mat"))
            .Asset<Model>()
            .Asset<Prefab>()
            .Asset<RenderTexture>()
            .Provides(static services => new JsonAssetFile<RenderTexture>(services.Get<JsonFormat>(), ".rtex"))
            .Asset<Script>()
            .Asset<Shader>()
            .Provides(static _ => new ShaderFile())
            .Asset<Texture>()
            .Settings(JsonTypes.Default.ViewSettings, "Rendering")
            .Settings(JsonTypes.Default.UpscalingSettings, "Rendering.Upscaling")
            .Settings(JsonTypes.Default.OutputSettings, "Rendering.Output", static log => new OutputSettings(log))
            .Settings(JsonTypes.Default.TextureSettings, "Rendering.Textures", static log => new TextureSettings(log))
            .Settings(JsonTypes.Default.LogFileSettings, "Debug.LogFile")
            .Settings(static services => services.Get<DebugViews>(), JsonTypes.Default.DebugViews, "Debug.Views")
            .Settings(static services => services.Get<World>(), JsonTypes.Default.IWorldSettings, "World")
            .Update(RefuseScreenshots);

    // What Core gives in place of a part that no gem of the run provides, so that no reader checks for null.
    private static void RegisterStandIns(GemRegistration gem) =>
        gem.Provides<IOsEvents>(static services => new NoOsEvents(services.Get<App>()))
            .Provides<IInput>(static _ => new NoInput())
            .Provides<IClipboard>(static _ => new AppClipboard())
            .Provides<IEcs>(static services => new NoEcs(services.Get<Log>()));

    // In a run with no GPU provider, Core's renderer is not made, so nothing would answer a request for a screenshot,
    // and the part that asked would wait with no end. The hook gives each request its failure.
    private static FrameHook RefuseScreenshots(Services services)
    {
        EventCoordinator events = services.Get<EventCoordinator>();
        RenderGraph graph = services.Get<RenderGraph>();
        Log log = services.Get<Log>();

        return (in frame) =>
        {
            foreach (ScreenshotRequested asked in frame.Events.Get<ScreenshotRequested>())
            {
                // The gems are made after Core, so whether the graph has a GPU is asked when a request comes.
                if (graph.Gpu is not null)
                    return;

                const string Error = "this run has no GPU provider";
                log.Error($"The screenshot {asked.Path} was not saved: {Error}.");
                events.Publish(new ScreenshotFailed(asked.Path, Error));
            }
        };
    }

    // One run, until its lifetime ends. The world starts from the bytes of the run before a reload, or from the entry
    // point of the project.
    private void Play(StartedGems started, Task<Result<byte[]>>? worldBytes)
    {
        Task.Run(Services.Get<AssetCache>().Sweep).FireAndForget(_log);
        ExitIfNoWindow();

        PumpThreads(started, worldBytes);
    }

    // The calling thread is the game thread while the world starts, then the platform thread. It is the game thread
    // again for what ends, after the last frame of the game thread.
    private void PumpThreads(StartedGems started, Task<Result<byte[]>>? worldBytes)
    {
        Threads threads = Services.Get<Threads>();
        World world = Services.Get<World>();
        EventCoordinator events = Services.Get<EventCoordinator>();
        FrameHandoff frames = Services.Get<FrameHandoff>();
        Metrics metrics = Services.Get<Metrics>();
        FrameHooks gems = new(started.Started, metrics, _time, _log);
        RenderSteps steps = Services.Get<RenderSteps>();
        RenderGraph graph = Services.Get<RenderGraph>();
        Screenshots screenshots = Services.Get<Screenshots>();

        using Subscription renderThread = threads.Start(
            EngineThread.Render,
            () => PumpRenderThread(steps, graph, screenshots, threads, frames, metrics)
        );
        world.Start(worldBytes?.WaitAsync(Lifetime), _terminal.Progress, Lifetime);
        using Subscription gameThread = threads.Start(
            EngineThread.Game,
            () => PumpGameThread(gems, threads, world, events, frames, metrics)
        );

        PumpPlatformThread(threads, Services.Get<IOsEvents>());
    }

    // Each turn: what was posted to the thread, then the events of the OS, which the pump waits a short time for.
    private void PumpPlatformThread(Threads threads, IOsEvents osEvents)
    {
        while (!Lifetime.IsCancellationRequested)
        {
            threads.Pump(EngineThread.Platform);
            osEvents.Pump();
        }
    }

    // Each frame waits until the render thread has taken it. So the next frame is worked out while this one draws,
    // and the game thread never runs more than one frame ahead.
    private void PumpGameThread(
        FrameHooks gems,
        Threads threads,
        World world,
        EventCoordinator events,
        FrameHandoff frames,
        Metrics metrics
    )
    {
        Frame frame = default;
        double owedSec = 0;
        double fixedSec = 0;

        // When the work of the frame started: the end of the last wait for the render thread.
        long? workStart = null;
        while (threads.IsRunning(EngineThread.Game))
        {
            threads.Pump(EngineThread.Game);

            // Under --fail-on-error, the first error ends the run.
            if (_log.HasFatalError)
                Exit();

            // The platform thread ends this thread when it next wakes. Until then, an ended run gets no frame.
            if (Lifetime.IsCancellationRequested)
                continue;

            long worldStart = metrics.StepDurations.Start(_time);
            world.Pump();
            metrics.StepDurations.RecordSince(
                worldStart,
                _time,
                new KeyValuePair<string, object?>(Metrics.StepTag, "World")
            );

            frame = frame.Next(_time, world.FrameTimeScale) with
            {
                IsPaused = world.IsTimeStill,
                Events = events.Take(),
            };

            // The time before the first frame is the load's, not a frame's.
            if (frame.Index > 0)
                metrics.FrameDurations.Record(frame.AppDeltaSec);

            workStart ??= _time.GetTimestamp();
            gems.Update(frame);
            RunFixedSteps();
            gems.LateUpdate(frame);
            frames.Publish(frame.Index);
            metrics.FrameWorkDurations.RecordSince(workStart.Value, _time);

            frames.WaitUntilTaken(frame.Index);
            workStart = _time.GetTimestamp();
        }

        // The fixed steps catch the simulation up with the frame. A fixed step sees its own time and no events.
        void RunFixedSteps()
        {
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

            // What is still owed is dropped, so a slow frame does not make the next frames slower still.
            if (owedSec >= FixedStepSec)
                owedSec = 0;
        }
    }

    // The render thread never waits for the game thread: each frame draws the newest frame that was published.
    private void PumpRenderThread(
        RenderSteps steps,
        RenderGraph graph,
        Screenshots screenshots,
        Threads threads,
        FrameHandoff frames,
        Metrics metrics
    )
    {
        Frame frame = default;
        while (threads.IsRunning(EngineThread.Render))
        {
            threads.Pump(EngineThread.Render);
            frames.Take();

            frame = frame.Next(_time, timeScale: 1);
            if (frame.Index > 0)
                metrics.RenderFrameDurations.Record(frame.AppDeltaSec);

            Render(frame, steps, graph, screenshots);
            frames.MarkDrawn();
        }
    }

    // The exit code of the process, or null while the app has a project to run. With no project, a job such as new is
    // done, or the project did not open.
    private int? FindExitCode()
    {
        if (_log.HasFatalError)
        {
            _log.Critical($"Exiting with code 2 due to logged errors. Error count: {_log.ErrorCount}");

            return 2;
        }

        if (Project is null)
            return _log.ErrorCount == 0 ? 0 : 1;

        return IsExiting ? 0 : null;
    }

    private void ExitIfNoWindow()
    {
        if (IsHeadless || Window is not null)
            return;

        _log.Warn(
            "No gem that the project lists provides a window (IWindow), so the run is exiting. List one, or use --headless."
        );
        Exit();
    }

    // After Exit: stops the wait for each open Critical past its time limit, with a warning. Then exits when none is
    // open, else looks again at the next limit.
    private void WaitForCriticalCompletionOrTimeout()
    {
        lock (_criticalLock)
        {
            if (!_isExitAsked || IsExiting)
                return;

            long now = _time.GetTimestamp();
            TimeSpan next = TimeSpan.MaxValue;
            foreach (Critical critical in _critical)
            {
                TimeSpan left = critical.Limit - _time.GetElapsedTime(critical.StartedTimestamp, now);
                if (left > TimeSpan.Zero)
                {
                    next = left < next ? left : next;

                    continue;
                }

                _log.Warn(
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Exits before {critical.Name} finishes: it is open longer than {critical.Limit.TotalSeconds} s."
                    )
                );
                _critical = _critical.Remove(critical);
            }

            if (_critical.Length > 0)
            {
                _criticalLimit.Change(next, Timeout.InfiniteTimeSpan);

                return;
            }
        }

        _exiting.Cancel();
    }
}
