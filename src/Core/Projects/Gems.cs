using System.Collections.Immutable;
using System.CommandLine;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Text.Json.Nodes;
using Magic.CommandLine;
using Magic.Debugging;
using Magic.Ecs;
using Magic.Events;
using Magic.Files;
using Magic.Graphics;
using Magic.Graphics.Api;
using Magic.Graphics.Gpu;
using Magic.Graphics.Graph;
using Magic.Graphics.Output;
using Magic.Graphics.Shaders;
using Magic.Graphics.Views;
using Magic.Media;
using Magic.Platform;
using Magic.Scripting;
using Magic.Threading;
using Magic.Utils;
using Magic.Worlds;

namespace Magic.Projects;

/// <summary>
/// The gems of a run: it makes them in their order, runs their hooks each frame, and ends them when it is disposed.
/// </summary>
/// <remarks>
/// A gem that cannot be made is logged, and the others go on without it. A gem that throws in a hook leaves the frame.
/// </remarks>
internal sealed class Gems : Disposable
{
    // In the order that they were made.
    private readonly List<LoadedGem> _loaded = [];

    private readonly RenderSteps _renderSteps;

    private readonly Rendering _rendering;

    // In the order that they were made, as query gems prints it.
    private readonly JsonArray _started = [];

    // The assets, asset types and components of each gem register before any gem is made, so a constructor finds them.
    // Each gem is then made in the order of the list, after the gems whose parts it takes.
    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "Whatever a gem's constructor throws, it is logged and the gem is not made; the others go on."
    )]
    public Gems(
        ImmutableArray<string> listed,
        string? projectCode,
        Assemblies assemblies,
        Services services,
        App app,
        Settings settings,
        IFileSystem files,
        Assets assets,
        World world,
        Rendering rendering
    )
    {
        _renderSteps = new(rendering.State);
        _rendering = rendering;

        // A gem that takes the world is made after the gem that the world is made from.
        services.Add(given =>
        {
            _ = given.Find<IEcs>();
            return world;
        });

        // The debug views that the gems register, which the console shows as DebugViews.All and DebugViews.Shown.
        DebugViews debugViews = rendering.DebugViews;
        services.Add(debugViews);

        // The world's assets on the GPU, made at a renderer's first ask, as they need the gems that provide the GPU and
        // the shader compiler.
        services.Add(rendering.Graph);
        services.Add(rendering.State);
        services.Add(static given => new Resources(
            given.Get<IGraphicsApi>(),
            given.Get<Threads>(),
            given.Get<RenderGraph>()
        ));
        services.Add(static given => new GpuMeshes(
            given.Get<Assets>(),
            given.Get<Resources>(),
            given.Find<IExtraGeometry>()
        ));
        services.Add(static given => new GpuTextures(
            given.Get<Assets>(),
            given.Get<Resources>(),
            given.Get<TextureSettings>()
        ));
        services.Add(static given => new GpuFailures(given.Get<Resources>()));
        services.Add(static given => new GpuMaterials(
            given.Get<Assets>(),
            given.Get<Resources>(),
            given.Get<IShaderCompiler>(),
            given.Get<GpuTextures>(),
            given.Get<GpuFailures>()
        ));

        // Core's rendering settings, which the renderer takes as services and the console shows under Rendering.
        ViewSettings view = GetCoreSettings<ViewSettings>(new("Rendering"));
        services.Add(view);
        UpscalingSettings upscaling = GetCoreSettings<UpscalingSettings>(new("Rendering.Upscaling"));
        services.Add(upscaling);
        OutputSettings output = GetCoreSettings<OutputSettings>(new("Rendering.Output"));
        TextureSettings textures = GetCoreSettings<TextureSettings>(
            new("Rendering.Textures") { Restart = [nameof(TextureSettings.Filter), nameof(TextureSettings.Anisotropy)] }
        );
        services.Add(textures);
        Track(settings.Register(debugViews, new SettingsKeys("DebugViews")));

        // The script classes and factories of the gems, for the gem that runs scripts.
        Scripts scripts = new();
        services.Add(scripts);

        // The console's own, which the host put among the services: it takes the commands of the gems.
        ICommandRegistrar commands = services.Get<ICommandRegistrar>();
        commands.Add(Create());

        // Each gem's parts and settings join the services, to be made when first asked for.
        List<LoadedGem> gems = [];
        foreach (RegisteredGem registered in GemRegistry.Register(assemblies, files, listed, projectCode))
        {
            GemDefinition definition = registered.Definition;
            if (FindClash(services, registered) is { } clash)
            {
                Log.Error(clash);
                continue;
            }

            LoadedGem gem = new(registered);
            foreach (ProvidedPart part in definition.Parts)
            {
                services.Add(part.Type, gem.Name, () => MakeNeeded(gem), null);
            }

            foreach (StoredSettings stored in definition.Settings)
            {
                services.Add(
                    stored.Type,
                    gem.Name,
                    () => MakeNeeded(gem),
                    given => stored.Create(given.Get<Settings>())
                );
            }

            if (registered.Resources is not null)
                assets.AddDirectory(registered.Resources, gem.Name);

            foreach (Action<Assets> addType in definition.AssetTypes)
            {
                addType(assets);
            }
            gem.Components = ComponentDefinitions.Register([.. definition.Components]);
            if (definition.Json is { } context)
                gem.Ends.Add(Json.Register(context));

            // A constructor may load an asset of a type that a gem made after it reads.
            gem.Waits = assets.Expect(gem.Name, [.. definition.Importers.Select(importer => importer.Type)]);
            gems.Add(gem);
        }

        foreach (LoadedGem gem in gems)
        {
            Make(gem);
        }

        if (_loaded.Exists(static gem => gem.Definition.Parts.Exists(part => part.Type == typeof(IGraphicsApi))))
        {
            Resources gpu = services.Get<Resources>();
            rendering.Initialize(
                gpu,
                services.Get<GpuMeshes>(),
                services.Get<GpuTextures>(),
                services.Get<GpuMaterials>(),
                services.Get<GpuFailures>(),
                assets,
                files,
                view,
                upscaling,
                output,
                world,
                services.Get<EventCoordinator>()
            );
            Track(_renderSteps.Register(rendering.CreateSteps()));
            commands.Add(gpu.Create());
        }

        // Once every gem renders, a gem that must take what no listed gem makes does not render until a gem that makes
        // it registers, so it holds no domain's loading back either.
        foreach (LoadedGem loaded in _loaded)
        {
            if (loaded.Instance is not { } instance || loaded.Steps.Any(static step => step.Missing is not null))
                continue;

            foreach (Func<object, IHookIntoDomainLoading> hooks in loaded.Definition.DomainLoadingHooks)
            {
                loaded.Ends.Add(world.Register(hooks(instance)));
            }
        }

        // Core's own settings, kept with the store while the gems run.
        T GetCoreSettings<T>(SettingsKeys keys)
            where T : class, ISettings, new()
        {
            T made = settings.Get<T>(keys);
            Track(settings.Register(made, keys));

            return made;
        }

        // A gem asked for by another gem that is being made; the services throw for the gem that asks.
        void MakeNeeded(LoadedGem gem)
        {
            if (!Make(gem))
                throw new InvalidOperationException($"it needs {gem.Name}, which was not made.");
        }

        // Sets up what the gem's object gives Core and the other gems.
        void GiveParts(LoadedGem gem, object made, Subscriptions ends)
        {
            GemDefinition definition = gem.Definition;
            foreach (ProvidedPart part in definition.Parts)
            {
                services.Set(part.Type, part.Get(made));
            }

            foreach (Func<object, Settings, Subscription> part in definition.SettingsParts)
            {
                ends.Add(part(made, settings));
            }

            foreach (Func<object, ILogSink> sink in definition.LogSinks)
            {
                ends.Add(Log.Register(sink(made)));
            }

            foreach (AssetPart part in definition.Importers.Concat(definition.Exporters))
            {
                ends.Add(part.Register(made, assets));
            }

            foreach (Func<object, IHookIntoWorldSave> hooks in definition.WorldSaveHooks)
            {
                ends.Add(world.Register(hooks(made)));
            }

            foreach (Func<object, Command> make in definition.Commands)
            {
                commands.Add(make(made));
            }

            // A gem that makes what another makes, or closes a cycle, renders nothing; the others go on.
            gem.Steps = [.. definition.Steps.Select(step => step(made))];
            try
            {
                ends.Add(_renderSteps.Register(gem.Steps));
            }
            catch (InvalidOperationException ex)
            {
                Log.Error($"Gem {gem.Name} renders nothing: {ex.Message}");
            }

            // What Core takes from a gem, which one gem provides.
            if (definition.FindPart<IEcs>(made) is { } ecs)
                ends.Add(world.Register(ecs));

            if (definition.FindPart<ISaveSerializer>(made) is { } serializer)
                ends.Add(world.Register(serializer));

            if (definition.FindPart<IPlatform>(made) is { } platform)
            {
                app.Platform = platform;
                ends.Add(new Subscription(() => app.Platform = null));
            }

            // A headless run has no window. The window is the gem's, which can't unload while the app holds it.
            if (!app.IsHeadless && definition.FindPart<IWindow>(made) is { } window)
            {
                app.Window = window;
                ends.Add(new Subscription(() => app.Window = null));
            }

            foreach (Func<object, IScriptFactory> factory in definition.ScriptFactories)
            {
                ends.Add(scripts.Add(factory(made)));
            }
        }

        // Makes gem and sets up what it gives Core, after the gems whose parts it takes. False when it was not made,
        // which the log says why. A gem being made is made already for what it asks of itself.
        bool Make(LoadedGem gem)
        {
            if (gem.State != GemState.Waiting)
                return gem.State != GemState.Failed;

            gem.State = GemState.Making;
            GemDefinition definition = gem.Definition;

            // A gem with no object gives only what needs none.
            object? made;
            try
            {
                made = definition.Create?.Invoke(services);
            }
            catch (Exception ex)
            {
                // A missing part, a gem it needs that wasn't made, or a gem that can't start says why in the message;
                // anything else is a bug in the gem, and its stack says where.
                string why = ex is InvalidOperationException ? ex.Message : ex.ToString();
                Log.Error($"Gem {gem.Name} was not made: {why}");
                gem.State = GemState.Failed;
                gem.Waits.Dispose();
                gem.Components.Dispose();
                gem.Ends.Dispose();

                return false;
            }

            // Last added ends first: the gem's parts, then its scripts and components, then the gem, then its JSON
            // contracts, which the gem's settings are kept with as it ends.
            gem.Instance = made;
            Subscriptions ends = gem.Ends;
            ends.Add(new Subscription(() => (made as IDisposable)?.Dispose()));
            ends.Add(gem.Components);
            if (definition.Scripts.Count > 0)
                ends.Add(scripts.Add(gem.Name, definition.Scripts));

            foreach (StoredSettings stored in definition.Settings)
            {
                if (services.Find(stored.Type) is ISettings stores)
                    ends.Add(stored.Register(settings, stores));
            }

            if (made is not null)
                GiveParts(gem, made, ends);

            gem.Waits.Dispose();
            gem.State = GemState.Made;
            _loaded.Add(gem);

            RegisteredGem registered = gem.Registered;
            string what = registered.Description.Length > 0 ? $": {registered.Description}" : string.Empty;
            Log.Info($"Gem {gem.Name} {registered.Version.ToString(3)} by {registered.Author} started{what}");
            _started.Add(
                new JsonObject
                {
                    ["name"] = gem.Name,
                    ["version"] = registered.Version.ToString(3),
                    ["author"] = registered.Author,
                    ["provides"] = new JsonArray([
                        .. definition.Parts.Select(part => JsonValue.Create(Services.FormatName(part.Type))),
                    ]),
                }
            );

            return true;
        }
    }

    // The update hooks run on the game thread, on each gem still in the frame, in the order that they were made.
    public void Update(in Frame frame) => RunHook(Metrics.Hook.Update, frame);

    public void FixedUpdate(in Frame frame) => RunHook(Metrics.Hook.FixedUpdate, frame);

    // The render thread schedules the parts that record this frame's GPU work.
    public void Render(in Frame frame) => _renderSteps.Run(frame, _rendering.Graph, _rendering.DebugViews.ShownView);

    // After the gems' late hooks, the world as they left it goes to the render thread.
    public void LateUpdate(in Frame frame) => RunHook(Metrics.Hook.LateUpdate, frame);

    /// <summary>
    /// <c>query gems</c>, which prints each gem that the run started.
    /// </summary>
    internal ConsoleQuery Create() =>
        new(
            "gems",
            "Prints each gem that the run started, with its version, its author and what it provides",
            _ => new JsonObject { ["gems"] = _started.DeepClone() }
        );

    // Stop the render thread first, so the gems end on the render thread.
    protected override void OnDispose()
    {
        for (int i = _loaded.Count - 1; i >= 0; i--)
        {
            Log.Info($"Unloading {_loaded[i].Name}.");
            _loaded[i].Ends.Dispose();
        }

        _loaded.Clear();
    }

    // Why the gem is refused when Core or another gem already provides one of its types, or null.
    private static string? FindClash(Services services, RegisteredGem gem)
    {
        IEnumerable<Type> types = gem
            .Definition.Parts.Select(part => part.Type)
            .Concat(gem.Definition.Settings.Select(stored => stored.Type));
        HashSet<Type> own = [];
        foreach (Type type in types)
        {
            string? owner = own.Add(type) ? services.FindOwner(type) : gem.Name;
            if (owner is null)
                continue;

            string who = owner == "Core" ? "Core" : $"gem {owner}";

            return $"Gem {gem.Name} provides {Services.FormatName(type)}, which {who} already provides.";
        }

        return null;
    }

    // A gem that throws leaves the frame.
    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "Whatever a gem throws, it is logged and the gem leaves the frame; the others go on."
    )]
    private static void RunHook(Metrics.Hook hook, in Frame frame, LoadedGem gem)
    {
        if (gem.HasFailed || gem.Instance is not IGem instance)
            return;

        long start = Metrics.HookDurations.Start();
        try
        {
            switch (hook)
            {
                case Metrics.Hook.Update:
                    instance.Update(in frame);
                    break;
                case Metrics.Hook.FixedUpdate:
                    instance.FixedUpdate(in frame);
                    break;
                case Metrics.Hook.LateUpdate:
                    instance.LateUpdate(in frame);
                    break;
                case Metrics.Hook.Render:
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
            new KeyValuePair<string, object?>(Metrics.HookTag, Metrics.HookName(hook))
        );
    }

    private void RunHook(Metrics.Hook hook, in Frame frame)
    {
        foreach (LoadedGem gem in _loaded)
        {
            RunHook(hook, frame, gem);
        }
    }

    private enum GemState
    {
        Waiting,
        Making,
        Made,
        Failed,
    }

    // A gem of the run from its registration to its end. Ends holds what ends with it, last added first.
    private sealed class LoadedGem(RegisteredGem registered)
    {
        public RegisteredGem Registered => registered;

        public string Name => registered.Name;

        public GemDefinition Definition => registered.Definition;

        public GemState State { get; set; }

        // The object that its EntryPoint made, when it has one.
        public object? Instance { get; set; }

        // The render steps that it registered.
        public ImmutableArray<RenderStep> Steps { get; set; } = [];

        public Subscriptions Ends { get; } = [];

        // Until it is made: the loads of the asset types it reads wait, and its components stay registered.
        public Subscription Waits { get; set; }

        public Subscription Components { get; set; }

        // The gem threw in a hook and no longer runs, but it still ends with the others.
        public bool HasFailed { get; set; }
    }
}
