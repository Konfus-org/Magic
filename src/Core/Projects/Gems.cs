using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reflection;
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
using Magic.Utils;
using Magic.Worlds;
using Microsoft.Extensions.DependencyInjection;

namespace Magic.Projects;

/// <summary>
/// The gems of a run: it makes them in their order, runs their hooks each frame, and ends them when it is disposed.
/// </summary>
/// <remarks>
/// A gem that cannot be made is logged, and the others go on without it. A gem that throws in a hook leaves the frame.
/// </remarks>
internal sealed class Gems : Disposable
{
    private readonly List<LoadedGem> _loaded = [];

    private readonly RenderSteps _renderSteps;

    private readonly Rendering _rendering;

    // In the order of the project's list, as query gems prints it.
    private readonly JsonArray _started = [];

    // The assets, asset types and code of a gem register before it is made, so that its constructor finds them.
    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "Whatever a gem's constructor throws, it is logged and the gem is not made; the others go on."
    )]
    public Gems(
        ImmutableArray<string> listed,
        string? projectCode,
        Assemblies assemblies,
        ServiceCollection services,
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

        // The debug views that the gems register, which the gems take as a service and the console shows as
        // DebugViews.All and DebugViews.Shown.
        DebugViews debugViews = rendering.DebugViews;
        services.AddSingleton(debugViews);

        // The world's assets on the GPU, made at a renderer's first ask, as they need the gems that provide the GPU and
        // the shader compiler.
        services.AddSingleton(rendering.Graph);
        services.AddSingleton(rendering.State);
        services.AddSingleton<Resources>();
        services.AddSingleton<GpuMeshes>();
        services.AddSingleton<GpuTextures>();
        services.AddSingleton<GpuFailures>();
        services.AddSingleton(static provider => new GpuMaterials(
            provider.GetRequiredService<Assets>(),
            provider.GetRequiredService<Resources>(),
            provider.GetRequiredService<IShaderCompiler>(),
            provider.GetRequiredService<GpuTextures>(),
            provider.GetRequiredService<GpuFailures>()
        ));

        // Core's rendering settings, which the renderer takes as services and the console shows under Rendering.
        ViewSettings view = settings.Get<ViewSettings>();
        services.AddSingleton(view);
        Track(settings.Register(view));
        UpscalingSettings upscaling = settings.Get<UpscalingSettings>();
        services.AddSingleton(upscaling);
        Track(settings.Register(upscaling));
        OutputSettings output = settings.Get<OutputSettings>();
        Track(settings.Register(output));
        TextureSettings textures = settings.Get<TextureSettings>();
        services.AddSingleton(textures);
        Track(settings.Register(textures));
        Track(settings.Register(debugViews));
        List<RegisteredGem> registered = GemRegistry.Register(assemblies, files, listed, projectCode, services);

        // Never disposed, since its singletons are the gems, which Dispose ends.
        services.MakeReadOnly();
        IServiceProvider provider = services.BuildServiceProvider();

        // The console's own, which the host put among the services: it takes the commands of each part.
        ICommandRegistrar commands = provider.GetRequiredService<ICommandRegistrar>();

        // A constructor may load an asset of a type a gem made after it reads.
        Subscription[] expected = [.. registered.Select(gem => assets.ExpectParts(gem.PartTypes))];

        // The console gets query gems, and the commands of each gem as it starts.
        commands.Register(this);
        foreach ((RegisteredGem gem, Subscription waits) in registered.Zip(expected))
        {
            if (gem.Resources is not null)
                assets.AddDirectory(gem.Resources, gem.Name);

            assets.AddTypes(gem.Type.Assembly);
            Subscription code = Assemblies.Register(gem.Type.Assembly);
            IGem made;
            try
            {
                made = (IGem)provider.GetRequiredService(gem.Type);
            }
            catch (Exception ex)
            {
                // A missing service, a gem it needs that wasn't made, or a gem that can't start says why in the
                // message; anything else is a bug in the gem, and its stack says where.
                string why = ex is InvalidOperationException ? ex.Message : ex.ToString();
                Log.Error($"Gem {gem.Name} was not made: {why}");
                waits.Dispose();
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

            // The gem's object is a part too, so a gem with one part can be that part.
            loaded.Parts.Add(made);
            foreach (PropertyInfo property in gem.Parts)
            {
                if (property.GetValue(made) is { } value)
                    loaded.Parts.Add(value);
                else
                    Log.Error($"Gem {gem.Name}'s part {property.Name} is null, so nothing it would do is set up.");
            }

            foreach (object part in loaded.Parts)
            {
                // Set the part up, until the gem ends, as each thing it is.
                loaded.Ends.Add(assets.RegisterPart(part));

                // The part is an IWindow in any mode, but a headless run has no window.
                if (part is IWindow window && !app.IsHeadless)
                {
                    app.Window = window;

                    // The window is the gem's, which can't unload while the app holds it.
                    loaded.Ends.Add(new Subscription(() => app.Window = null));
                }

                if (part is IPlatform platform)
                {
                    app.Platform = platform;
                    loaded.Ends.Add(new Subscription(() => app.Platform = null));
                }

                if (part is ISettings partSettings)
                    loaded.Ends.Add(settings.Register(partSettings));

                if (part is ILogSink sink)
                    loaded.Ends.Add(Log.Register(sink));

                commands.Register(part);

                if (part is IEcs ecs)
                    loaded.Ends.Add(world.Register(ecs));

                if (part is ISaveSerializer serializer)
                    loaded.Ends.Add(world.Register(serializer));

                if (part is IHookIntoWorldSave saving)
                    loaded.Ends.Add(world.Register(saving));

                // A gem that makes what another makes, or closes a cycle, renders nothing; the others go on.
                try
                {
                    loaded.Ends.Add(_renderSteps.Register(part));
                }
                catch (InvalidOperationException ex)
                {
                    Log.Error($"Gem {gem.Name} renders nothing: {ex.Message}");
                }
            }

            // What a part reads was expected by its property's type, which can be a base of the part's class.
            waits.Dispose();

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

        LoadedGem? gpuProvider = _loaded.Find(static gem => gem.Parts.OfType<IGraphicsApi>().Any());
        if (gpuProvider is not null)
        {
            Resources gpu = provider.GetRequiredService<Resources>();
            rendering.Initialize(
                gpu,
                provider.GetRequiredService<GpuMeshes>(),
                provider.GetRequiredService<GpuTextures>(),
                provider.GetRequiredService<GpuMaterials>(),
                provider.GetRequiredService<GpuFailures>(),
                assets,
                files,
                view,
                upscaling,
                output,
                world,
                provider.GetRequiredService<EventCoordinator>()
            );
            Track(_renderSteps.Register(rendering));
            commands.Register(gpu);
        }

        // Once every gem renders, a gem that must take what no listed gem makes does not render until a gem that makes
        // it registers, so it holds no domain's loading back either.
        foreach (LoadedGem loaded in _loaded)
        {
            if (loaded.Parts.Exists(_renderSteps.HasMissingInput))
                continue;

            foreach (IHookIntoDomainLoading hooks in loaded.Parts.OfType<IHookIntoDomainLoading>())
            {
                loaded.Ends.Add(world.Register(hooks));
            }
        }
    }

    // The update hooks run on the game thread, on each gem still in the frame, in the order that they were made.
    public void Update(in Frame frame) => RunHook(Metrics.Hook.Update, frame);

    public void FixedUpdate(in Frame frame) => RunHook(Metrics.Hook.FixedUpdate, frame);

    // The render thread schedules the parts that record this frame's GPU work.
    public void Render(in Frame frame) => _renderSteps.Run(frame, _rendering.Graph, _rendering.DebugViews.ShownView);

    // After the gems' late hooks, the world as they left it goes to the render thread.
    public void LateUpdate(in Frame frame) => RunHook(Metrics.Hook.LateUpdate, frame);

    [ConsoleQuery("gems", "Prints each gem that the run started, with its version, its author and what it provides")]
    public JsonObject DescribeGems() => new() { ["gems"] = _started.DeepClone() };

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

    // A gem that throws leaves the frame.
    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "Whatever a gem throws, it is logged and the gem leaves the frame; the others go on."
    )]
    private static void RunHook(Metrics.Hook hook, in Frame frame, LoadedGem gem)
    {
        if (gem.HasFailed)
            return;

        long start = Metrics.HookDurations.Start();
        try
        {
            switch (hook)
            {
                case Metrics.Hook.Update:
                    gem.Instance.Update(in frame);
                    break;
                case Metrics.Hook.FixedUpdate:
                    gem.Instance.FixedUpdate(in frame);
                    break;
                case Metrics.Hook.LateUpdate:
                    gem.Instance.LateUpdate(in frame);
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

    // Ends holds what ends with the gem, last added first: the subscriptions of its parts, then its code, then the gem.
    private sealed record LoadedGem(IGem Instance, List<object> Parts, string Name, Subscriptions Ends)
    {
        // The gem threw in a hook and no longer runs, but it still ends with the others.
        public bool HasFailed { get; set; }
    }
}
