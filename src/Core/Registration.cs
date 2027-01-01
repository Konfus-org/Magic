using Magic.CLI.BuiltIn;
using Magic.Debugging;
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
using Magic.Scripting;
using Magic.Threading;
using Magic.Worlds;

namespace Magic;

/// <summary>
/// What Core itself gives a run, described as a gem describes itself: its parts, its components, its asset types and
/// its settings.
/// </summary>
/// <remarks>
/// A run makes them in this order: <see cref="Core"/>, the gems of the project, <see cref="Cli"/>, then
/// <see cref="Rendering"/>. Each ends in the reverse order, so Core ends after the gems. Each run makes its own, as
/// it loads its gems new, so no gem carries what the run before left.
/// </remarks>
internal sealed class Registration
{
    public const string CoreName = "Core";

    public const string CliName = "CLI";

    public Registration()
    {
        Version version = typeof(Registration).Assembly.GetName().Version ?? new Version(1, 0, 0);

        Core = CreateGem(CoreName, "The engine itself.", version, Register);
        Cli = CreateGem(
            CliName,
            "The commands of Core's features, and what runs each typed line.",
            version,
            BuiltInCommands.Register
        );
        Rendering = CreateGem("Rendering", "Core's renderer of the world.", version, RegisterRendering);
        StandIns = CreateGem(
            CoreName,
            "Core's stand-ins for the parts of a platform gem and for the ECS.",
            version,
            static gem =>
                gem.Provides<IOsEvents>(static services => new NoOsEvents(services.Get<App>()))
                    .Provides<IInput>(static _ => new NoInput())
                    .Provides<IClipboard>(static _ => new AppClipboard())
                    .Provides<IEcs>(static services => new NoEcs(services.Get<Log>()))
        );
    }

    // Core as the first gem of each run: what each gem can take.
    public LoadedGem Core { get; }

    // The CLI and the commands of Core's features. It comes after the gems, so that the commands run after the
    // updates of the gems, and the commands of the gems come first.
    public LoadedGem Cli { get; }

    // Core's renderer of the world. It comes after the gems, because one of them provides the GPU. Without a GPU, a
    // run does not make it.
    public LoadedGem Rendering { get; }

    // What Core gives in place of a part that no gem of the run provides, so that no reader checks for null.
    public LoadedGem StandIns { get; }

    // A part is made when another part first takes it, or else in the order of this list. So each part is below
    // the parts that it takes.
    private static void Register(GemDescription gem) =>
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
            // Core's own components and asset types are in this description, so their tables take them from it.
            .Provides(_ => new ComponentTypes(gem.ComponentTypes))
            .Provides(static _ => new ScriptTypes())
            .Provides(static _ => new TagNames())
            .Provides(static services => new MaterialSets(services.Get<TimeProvider>()))
            .Provides(static _ => new ScriptValueSets())
            .Provides(static services => new JsonFormat(
                services.Get<JsonContexts>().All,
                services.Get<HandleRecords>(),
                new ComponentJsonConverter(services.Get<ComponentTypes>()),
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
            .Component(JsonTypes.Default.PostProcessing)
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

    private static LoadedGem CreateGem(
        string name,
        string description,
        Version version,
        Action<GemDescription> register
    ) => new(name, "Magic", description, version, GemDescription.Describe(name, register), [], null);

    private static void RegisterRendering(GemDescription gem) =>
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
}
