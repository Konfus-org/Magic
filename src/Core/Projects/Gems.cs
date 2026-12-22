using System.Collections.Immutable;
using System.CommandLine;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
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
using Magic.Media.Pipeline;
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

    // The gems are made in the order of the list. A part that another part takes is made before it.
    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "Whatever a part's constructor throws, it is logged and its gem is not made; the others go on."
    )]
    internal Gems(
        IReadOnlyList<RegisteredGem> registeredGems,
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
        ViewSettings view = GetCoreSettings(CoreJson.Default.ViewSettings);
        services.Add(view);
        UpscalingSettings upscaling = GetCoreSettings(CoreJson.Default.UpscalingSettings);
        services.Add(upscaling);
        OutputSettings output = GetCoreSettings(CoreJson.Default.OutputSettings);
        TextureSettings textures = GetCoreSettings(CoreJson.Default.TextureSettings);
        services.Add(textures);
        Track(settings.Register(debugViews, CoreJson.Default.DebugViews));

        // The script classes and factories of the gems, for the gem that runs scripts.
        Scripts scripts = new();
        services.Add(scripts);

        // The console commands of Core and the gems, for the gem that runs a console.
        ConsoleCommands commands = new();
        services.Add(commands);
        commands.Add(Create());

        // Each gem's parts and settings join the services, to be made when first asked for. Its asset directory, asset
        // types and components register now, before any part is made, so a constructor finds them.
        bool hasGpu = false;
        HashSet<object> taken = [with(ReferenceEqualityComparer.Instance)];
        List<LoadedGem> gems = [];
        foreach (RegisteredGem registered in registeredGems)
        {
            GemDescription given = registered.Given;
            if (FindClash(services, registered) is { } clash)
            {
                Log.Error(clash);
                continue;
            }

            LoadedGem gem = new(registered);
            foreach (ProvidedPart part in given.Parts)
            {
                services.Add(part.Type, gem.Name, parts => MakePart(gem, part, parts));
            }

            foreach (StoredSettings stored in given.StoredSettings)
            {
                services.Add(
                    stored.Type,
                    gem.Name,
                    _ =>
                    {
                        ISettings made = stored.Create(settings);
                        Track(stored.Register(settings, made));

                        return made;
                    }
                );
            }

            if (registered.Resources is not null)
                assets.AddDirectory(registered.Resources, gem.Name);

            foreach (Action<Assets> addType in given.AssetTypes)
            {
                addType(assets);
            }

            gem.Components = ComponentDefinitions.Register([.. given.Components]);
            gems.Add(gem);
        }

        // One dialect for the run: it ends after the last part, which may still write its types as it ends.
        Track(Json.Register([.. gems.SelectMany(gem => gem.Given.Contexts)]));

        // A constructor may load an asset of a type that a part made after it reads.
        Subscription importersWait = assets.ExpectImporters();
        foreach (LoadedGem gem in gems)
        {
            Make(gem);
        }

        importersWait.Dispose();

        if (hasGpu)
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
            if (loaded.Steps.Any(static step => step.Missing is not null))
                continue;

            foreach (IHookIntoDomainLoading hooks in loaded.LoadingHooks)
            {
                Track(world.Register(hooks));
            }
        }

        // Core's own settings, kept with the store while the gems run.
        T GetCoreSettings<T>(JsonTypeInfo<T> contract)
            where T : class, ISettings<T>, new()
        {
            T made = settings.Get(contract);
            Track(settings.Register(made, contract));

            return made;
        }

        // Makes a part when it is first asked for, and gives Core what the part is. A part that cannot be made fails
        // its gem, and the part that asked for it.
        object MakePart(LoadedGem gem, ProvidedPart part, Services parts)
        {
            if (gem.HasFailed)
                throw new InvalidOperationException($"it needs {gem.Name}, which was not made.");

            object made;
            try
            {
                made = part.Make(parts);
            }
            catch (Exception ex)
            {
                Fail(gem, ex);

                throw new InvalidOperationException($"it needs {gem.Name}, which was not made.");
            }

            Take(gem, made);

            return made;
        }

        // What Core does with a part, by what the part is. It ends in reverse order when the run ends: what Core took
        // of the part, then the part. A part that is provided as two types is taken one time.
        void Take(LoadedGem gem, object part)
        {
            if (!taken.Add(part))
                return;

            Track(new Subscription(() => (part as IDisposable)?.Dispose()));
            if (part is IEcs ecs)
                Track(world.Register(ecs));

            if (part is ISaveSerializer serializer)
                Track(world.Register(serializer));

            if (part is IPlatform platform)
            {
                app.Platform = platform;
                Track(() => app.Platform = null);
            }

            // A headless run has no window. The window is the gem's, which can't unload while the app holds it.
            if (part is IWindow window && !app.IsHeadless)
            {
                app.Window = window;
                Track(() => app.Window = null);
            }

            hasGpu |= part is IGraphicsApi;
            if (part is ILogSink sink)
                Track(Log.Register(sink, GemName.Of(part.GetType())));

            if (part is IAssetImporter importer)
                Track(importer.RegisterWith(assets));

            if (part is IAssetExporter exporter)
                Track(exporter.RegisterWith(assets));

            if (part is IHookIntoWorldSave saveHooks)
                Track(world.Register(saveHooks));

            if (part is IHookIntoDomainLoading loadingHooks)
                gem.LoadingHooks.Add(loadingHooks);

            if (part is IScriptFactory factory)
                Track(scripts.Add(factory));
        }

        // A missing part, a gem it needs that wasn't made, or a part that can't start says why in the message; anything
        // else is a bug in the gem, and its stack says where.
        void Fail(LoadedGem gem, Exception ex)
        {
            if (gem.HasFailed)
                return;

            string why = ex is InvalidOperationException ? ex.Message : ex.ToString();
            Log.Error($"Gem {gem.Name} was not made: {why}");
            gem.HasFailed = true;
            gem.Components.Dispose();
        }

        // Makes each part of gem that no other part asked for yet, and sets up what the gem runs each frame.
        void Make(LoadedGem gem)
        {
            GemDescription given = gem.Given;
            try
            {
                foreach (StoredSettings stored in given.StoredSettings)
                {
                    _ = services.Find(stored.Type);
                }

                foreach (ProvidedPart part in given.Parts)
                {
                    _ = services.Find(part.Type);
                }

                foreach (Func<Services, Settings, Subscription> register in given.PartSettings)
                {
                    Track(register(services, settings));
                }

                gem.Updates = [.. given.Updates.Select(hook => hook(services))];
                gem.FixedUpdates = [.. given.FixedUpdates.Select(hook => hook(services))];
                gem.LateUpdates = [.. given.LateUpdates.Select(hook => hook(services))];
                gem.Steps = [.. given.Steps.Select(step => step(services))];
                foreach (Func<Services, DebugView> view in given.DebugViews)
                {
                    Track(debugViews.Register(view(services)));
                }

                foreach (Func<Services, Command> make in given.Commands)
                {
                    commands.Add(make(services));
                }
            }
            catch (Exception ex)
            {
                Fail(gem, ex);

                return;
            }

            if (gem.HasFailed)
                return;

            Track(gem.Components);
            if (given.Scripts.Count > 0)
                Track(scripts.Add(gem.Name, given.Scripts));

            // A gem that makes what another makes, or closes a cycle, renders nothing; the others go on.
            try
            {
                Track(_renderSteps.Register(gem.Steps));
            }
            catch (InvalidOperationException ex)
            {
                Log.Error($"Gem {gem.Name} renders nothing: {ex.Message}");
            }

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
                        .. given.Parts.Select(part => JsonValue.Create(Services.FormatName(part.Type))),
                    ]),
                }
            );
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

    // Stop the render thread first, so the parts end on the render thread. They end in reverse order of their making.
    protected override void OnDispose() => _loaded.Clear();

    // Why the gem is refused when Core or another gem already provides one of its types, or null.
    private static string? FindClash(Services services, RegisteredGem gem)
    {
        IEnumerable<Type> types = gem
            .Given.Parts.Select(part => part.Type)
            .Concat(gem.Given.StoredSettings.Select(stored => stored.Type));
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
        ImmutableArray<FrameHook> hooks = hook switch
        {
            Metrics.Hook.Update => gem.Updates,
            Metrics.Hook.FixedUpdate => gem.FixedUpdates,
            Metrics.Hook.LateUpdate => gem.LateUpdates,
            Metrics.Hook.Render or _ => throw new ArgumentOutOfRangeException(
                nameof(hook),
                hook,
                "There is no such hook."
            ),
        };
        if (gem.HasFailed || hooks.IsEmpty)
            return;

        long start = Metrics.HookDurations.Start();
        try
        {
            foreach (FrameHook run in hooks)
            {
                run(in frame);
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

    // A gem of the run from its registration to its end.
    private sealed class LoadedGem(RegisteredGem registered)
    {
        public RegisteredGem Registered => registered;

        public string Name => registered.Name;

        public GemDescription Given => registered.Given;

        // What it runs each frame, in the order of its calls.
        public ImmutableArray<FrameHook> Updates { get; set; } = [];

        public ImmutableArray<FrameHook> FixedUpdates { get; set; } = [];

        public ImmutableArray<FrameHook> LateUpdates { get; set; } = [];

        // The render steps that it registered.
        public ImmutableArray<RenderStep> Steps { get; set; } = [];

        // The parts that hook into the loading of a domain, which register when every gem renders.
        public List<IHookIntoDomainLoading> LoadingHooks { get; } = [];

        // Its components stay registered until it ends, or until it is not made.
        public Subscription Components { get; set; }

        // A part of it was not made, or it threw in a hook and no longer runs. Its made parts still end with the others.
        public bool HasFailed { get; set; }
    }
}
