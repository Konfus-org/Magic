using Magic.CommandLine;
using Magic.Debugging;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Events;
using Magic.Files;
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
using Magic.Projects;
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
        // The metrics and their log are the first parts that Core gives, so that the log listens before an importer or
        // the world loads.
        gem.Provides(static _ => new Metrics())
            .Provides(static services => new MetricsLog(
                services.Get<Metrics>(),
                services.Get<TimeProvider>(),
                services.Get<Log>()
            ))
            .Provides(static _ => new EventCoordinator())
            .Provides(static services => new Threads(services.Get<Log>()))
            .Provides(static services => new BuildCache(
                services.Get<IFileSystem>(),
                services.Get<App>(),
                services.Get<Log>()
            ))
            .Provides(static services => new Assets(
                services.Get<IFileSystem>(),
                services.Get<JsonDialect>(),
                services.Get<HandleRecords>(),
                services.Get<BuildCache>(),
                services.Get<EventCoordinator>(),
                services.Get<Metrics>(),
                services.Get<App>(),
                services.Get<Log>()
            ))
            .Provides(static _ => new HandleRecords())
            .Provides(static _ => new ComponentDefinitions())
            .Provides(static _ => new TagNames())
            .Provides(static _ => new MaterialSets())
            .Provides(static _ => new ScriptValueSets())
            .Provides(static services => new JsonDialect(
                services.Get<JsonContexts>().All,
                services.Get<HandleRecords>(),
                new ComponentJsonConverter(services.Get<ComponentDefinitions>()),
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
                services.Find<IEcs>(),
                services.Find<ISaveSerializer>(),
                services.Get<Log>()
            ))
            .Provides(static services => new RenderState(services.Get<Log>()))
            .Provides(static services => new RenderGraph(services.Get<RenderState>(), services.Get<Log>()))
            .Provides(static services => new FrameHandoff(services.Get<Threads>()))
            .Provides(static services => new DebugViews(services.Get<Log>()))
            .Provides(static _ => new Scripts())
            .Provides(static _ => new CliCommands())
            .Command(static services => StatsQuery.Create(services.Get<MetricsLog>(), services.Get<Log>()))
            .Command(static services =>
                FlushCommand.Create(services.Get<RenderGraph>(), services.Get<World>(), services.Get<FrameHandoff>())
            )
            .Command(static services =>
                WaitDrawnCommand.Create(services.Get<RenderGraph>(), services.Get<FrameHandoff>(), services.Get<Log>())
            )
            .Component(Contracts.Default.Ambiance)
            .Component(Contracts.Default.Camera)
            .Component(Contracts.Default.Contacts)
            .Component(Contracts.Default.DirectionalLight)
            .Component(Contracts.Default.Owner)
            .Component(Contracts.Default.Physics)
            .Component(Contracts.Default.PointLight)
            .Component(Contracts.Default.PostProcessing)
            .Component(Contracts.Default.RectLight)
            .Component(Contracts.Default.Reflection)
            .Component(Contracts.Default.Renderer)
            .Component(Contracts.Default.ScriptContainer)
            .Component(Contracts.Default.Sky)
            .Component(Contracts.Default.Sound)
            .Component(Contracts.Default.SpotLight)
            .Component(Contracts.Default.Tags)
            .Component(Contracts.Default.Transform)
            .Component(Contracts.Default.Volume)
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
            .Settings(Contracts.Default.ViewSettings, "Rendering")
            .Settings(Contracts.Default.UpscalingSettings, "Rendering.Upscaling")
            .Settings(Contracts.Default.OutputSettings, "Rendering.Output", static log => new OutputSettings(log))
            .Settings(Contracts.Default.TextureSettings, "Rendering.Textures", static log => new TextureSettings(log))
            .Settings(static services => services.Get<DebugViews>(), Contracts.Default.DebugViews, "DebugViews")
            .Settings(static services => services.Get<World>(), Contracts.Default.IWorldSettings, "World")
            .Update(RefuseScreenshots);

    // In a run with no GPU provider, Core's renderer is not made, so nothing would answer a request for a screenshot,
    // and the part that asked would wait with no end. The hook gives each request its failure.
    private static FrameHook RefuseScreenshots(Services services)
    {
        EventCoordinator events = services.Get<EventCoordinator>();
        Log log = services.Get<Log>();

        return (in frame) =>
        {
            foreach (ScreenshotRequested asked in frame.Events.Get<ScreenshotRequested>())
            {
                // The gems are made after Core, so the provider is looked for when a request comes.
                if (services.Find<IGraphicsApi>() is not null)
                    return;

                const string Error = "this run has no GPU provider";
                log.Error($"The screenshot {asked.Path} could not be saved: {Error}.");
                events.Publish(new ScreenshotFailed(asked.Path, Error));
            }
        };
    }

    private static void RegisterRendering(GemDescription gem) =>
        gem.Provides(static services =>
            {
                RenderGraph graph = services.Get<RenderGraph>();
                Resources gpu = new(services.Get<IGraphicsApi>(), services.Get<Threads>(), graph, services.Get<Log>());
                graph.Gpu = gpu;

                return gpu;
            })
            .Provides(static services => new GpuMeshes(
                services.Get<Assets>(),
                services.Get<Resources>(),
                services.Find<IExtraGeometry>(),
                services.Get<Log>()
            ))
            .Provides(static services => new GpuTextures(
                services.Get<Assets>(),
                services.Get<Resources>(),
                services.Get<TextureSettings>(),
                services.Get<Log>()
            ))
            .Provides(static services => new GpuFailures(services.Get<Resources>(), services.Get<Log>()))
            .Provides(static services => new GpuMaterials(
                services.Get<Assets>(),
                services.Get<Resources>(),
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
                services.Get<OutputSettings>()
            ))
            .Provides(static services => new Rendering(
                services.Get<Assets>(),
                services.Get<IFileSystem>(),
                services.Get<EventCoordinator>(),
                services.Get<World>(),
                services.Get<FrameHandoff>(),
                services.Get<Cover>(),
                services.Get<Resources>(),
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
            .DebugView(static services => services.Get<Rendering>().DepthView)
            .Command(static services => services.Get<Resources>().CreateQuery(services.Get<App>().Lifetime));
}
