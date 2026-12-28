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
using Magic.Media;
using Magic.Media.Pipeline;
using Magic.Scripting;
using Magic.Threading;
using Magic.Worlds;

namespace Magic;

/// <summary>
/// What Core itself gives the engine, described as a gem describes itself: its parts, its components, its asset types
/// and its settings.
/// </summary>
/// <remarks>
/// Core's parts and settings join the services of each run before those of the gems, and they end after them.
/// </remarks>
internal static class Registration
{
    /// <summary>
    /// Core as the first gem of each run.
    /// </summary>
    public static RegisteredGem Core { get; } =
        new(
            "Core",
            "Magic",
            "The engine itself.",
            typeof(Registration).Assembly.GetName().Version ?? new Version(1, 0, 0),
            GemDescription.Describe("Core", Register),
            [],
            null
        );

    /// <summary>
    /// The CLI and the commands of Core's features, which a run makes after the gems: the commands run after the
    /// updates of the gems, and the commands of the gems come first.
    /// </summary>
    public static RegisteredGem CLI { get; } =
        new(
            "CLI",
            "Magic",
            "The commands of Core's features, and what runs each typed line.",
            typeof(Registration).Assembly.GetName().Version ?? new Version(1, 0, 0),
            GemDescription.Describe("CLI", BuiltInCommands.Register),
            [],
            null
        );

    /// <summary>
    /// Core's renderer of the world, which a run makes after the gems when one of them provides the GPU.
    /// </summary>
    public static RegisteredGem Rendering { get; } =
        new(
            "Rendering",
            "Magic",
            "Core's renderer of the world.",
            typeof(Registration).Assembly.GetName().Version ?? new Version(1, 0, 0),
            GemDescription.Describe("Rendering", RegisterRendering),
            [],
            null
        );

    public static void Register(GemDescription gem) =>
        // The metrics and their sampler are the first parts that Core gives, so that the sampler listens before an
        // importer or the world loads.
        gem.Provides(static _ => new Metrics())
            .Provides(static services => new MetricsSampler(
                services.Get<Metrics>(),
                services.Get<TimeProvider>(),
                services.Get<Log>()
            ))
            .Provides(static _ => new EventCoordinator())
            .Provides(static services => new Threads(services.Get<Log>()))
            .Provides(static services => new AssetCache(
                services.Get<IFileSystem>(),
                services.Get<Folders>(),
                services.Get<App>(),
                services.Get<TimeProvider>(),
                services.Get<Log>()
            ))
            .Provides(static services => new Assets(
                services.Get<IFileSystem>(),
                services.Get<Folders>(),
                services.Get<JsonDialect>(),
                services.Get<HandleRecords>(),
                services.Get<AssetCache>(),
                services.Get<EventCoordinator>(),
                services.Get<Metrics>(),
                services.Get<App>(),
                services.Get<TimeProvider>(),
                services.Get<Log>()
            ))
            .Provides(static _ => new HandleRecords())
            .Provides(static _ => new ComponentTypes())
            .Provides(static _ => new TagNames())
            .Provides(static services => new MaterialSets(services.Get<TimeProvider>()))
            .Provides(static _ => new ScriptValueSets())
            .Provides(static services => new JsonDialect(
                services.Get<JsonContexts>().All,
                services.Get<HandleRecords>(),
                new ComponentJsonConverter(services.Get<ComponentTypes>()),
                new MaterialSetJsonConverter(services.Get<MaterialSets>()),
                new ScriptContainerJsonConverter(services.Get<ScriptValueSets>())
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
                services.Get<JsonDialect>(),
                services.Find<IEcs>(),
                services.Find<ISaveSerializer>(),
                services.Get<SavedWorld>(),
                services.Get<TimeProvider>(),
                services.Get<Log>()
            ))
            .Provides(static services => new RenderState(services.Get<Log>()))
            .Provides(static services => new RenderGraph(services.Get<RenderState>(), services.Get<Log>()))
            .Provides(static services => new FrameHandoff(services.Get<Threads>()))
            .Provides(static services => new DebugViews(services.Get<Log>()))
            .Provides(static _ => new ScriptTypes())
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
            .Provides(static services => new JsonAssetFile<Curve>(services.Get<JsonDialect>(), ".curve"))
            .Asset<Domain>()
            .Asset<Font>()
            .Asset<Icon>()
            .Provides(static services => new JsonAssetFile<Icon>(services.Get<JsonDialect>(), ".icon"))
            .Asset<Material>()
            .Provides(static services => new JsonAssetFile<Material>(services.Get<JsonDialect>(), ".mat"))
            .Asset<Model>()
            .Asset<Prefab>()
            .Asset<RenderTexture>()
            .Provides(static services => new JsonAssetFile<RenderTexture>(services.Get<JsonDialect>(), ".rtex"))
            .Asset<Script>()
            .Asset<Shader>()
            .Provides(static _ => new ShaderFile())
            .Asset<Texture>()
            .Settings(JsonTypes.Default.ViewSettings, "Rendering")
            .Settings(JsonTypes.Default.UpscalingSettings, "Rendering.Upscaling")
            .Settings(JsonTypes.Default.OutputSettings, "Rendering.Output", static log => new OutputSettings(log))
            .Settings(JsonTypes.Default.TextureSettings, "Rendering.Textures", static log => new TextureSettings(log))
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

    private static void RegisterRendering(GemDescription gem) =>
        gem.Provides(static services =>
            {
                RenderGraph graph = services.Get<RenderGraph>();
                GpuResources gpu = new(services.Get<IGraphicsApi>(), services.Get<Threads>(), graph);
                graph.Gpu = gpu;

                return gpu;
            })
            .Provides(static services => new GpuMeshes(
                services.Get<Assets>(),
                services.Get<GpuResources>(),
                services.Find<IExtraGeometry>(),
                services.Get<Log>()
            ))
            .Provides(static services => new GpuTextures(
                services.Get<Assets>(),
                services.Get<GpuResources>(),
                services.Get<TextureSettings>(),
                services.Get<Log>()
            ))
            .Provides(static services => new GpuFailures(services.Get<GpuResources>(), services.Get<Log>()))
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
                services.Get<IFileSystem>(),
                services.Get<EventCoordinator>(),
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
            .Render<Rendering, ShowInputs>(
                static part => part.RenderShow,
                static inputs => new(inputs.Get<RenderViews>(), inputs.Get<RenderView>(), inputs.Get<Picture>())
            )
            .DebugView(static services => services.Get<Rendering>().DepthView);
}
