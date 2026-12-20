using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;
using Magic.CommandLine;
using Magic.Debugging;
using Magic.Ecs;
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
    // Made one time, as the tags of the metric.
    private static readonly string[] _hookNames = Enum.GetNames<Hook>();

    private readonly List<LoadedGem> _loaded = [];

    // In the order of the project's list, as query gems prints it.
    private readonly JsonArray _started = [];

    private readonly RenderSteps _renderSteps;

    // Each Render records into it, and the GPU provider presents it. Use it only on the render thread.
    private readonly RenderGraph _graph;

    private readonly LoadedGem? _gpuProvider;

    private readonly World _world;

    // Core's world step, which puts the world on the GPU for the renderers. Null without a GPU provider.
    private readonly WorldStep? _worldStep;

    // Core's output, which shows the views that the renderers hand it. Null without a GPU provider.
    private readonly OutputStep? _output;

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
        World world
    )
    {
        // The debug views that the gems register, which the gems take as a service and the console shows as
        // DebugViews.All and DebugViews.Shown.
        DebugViews debugViews = new();
        _renderSteps = new RenderSteps(debugViews);
        _graph = new RenderGraph(_renderSteps);
        services.AddSingleton(debugViews);

        // The world's assets on the GPU, made at a renderer's first ask, as they need the gems that provide the GPU and
        // the shader compiler.
        services.AddSingleton(_graph);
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
        services.AddSingleton<WorldStep>();
        services.AddSingleton<ViewStep>();
        services.AddSingleton<OutputStep>();

        // The size and the exposure of each view, which the renderer takes as a service and the console shows as View.
        ViewSettings view = settings.Get<ViewSettings>();
        services.AddSingleton(view);
        Track(settings.Register(view));
        Track(settings.Register(debugViews));
        _world = world;
        List<RegisteredGem> registered = GemRegistry.Register(assemblies, files, listed, projectCode, services);

        // Never disposed, since its singletons are the gems, which Dispose ends.
        services.MakeReadOnly();
        IServiceProvider provider = services.BuildServiceProvider();

        // The console's own, which the host put among the services: it takes the commands of each part.
        ConsoleCommands commands = provider.GetRequiredService<ConsoleCommands>();

        // A constructor may load an asset of a type a gem made after it reads.
        Subscription[] expected = [.. registered.Select(gem => assets.ExpectParts(gem.PartTypes))];

        // The console gets query gems, and the commands of each gem as it starts.
        commands.Add(this);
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

                commands.Add(part);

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

        _gpuProvider = _loaded.Find(static gem => gem.Parts.OfType<IGraphicsApi>().Any());
        _graph.Gpu = _gpuProvider is null ? null : provider.GetRequiredService<Resources>();
        if (_graph.Gpu is { } resources)
            commands.Add(resources);

        if (_gpuProvider is not null)
        {
            _worldStep = MakeStep<WorldStep>(provider, "The world is not put on the GPU");
            if (_worldStep is not null)
                Track(world.Register(_worldStep));

            MakeStep<ViewStep>(provider, "The views are not made");
            _output = MakeStep<OutputStep>(provider, "The views are not shown");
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
    public void Update(in Frame frame) => RunHook(Hook.Update, frame);

    public void FixedUpdate(in Frame frame) => RunHook(Hook.FixedUpdate, frame);

    // After the gems' late hooks, the world as they left it goes to the render thread.
    public void LateUpdate(in Frame frame)
    {
        RunHook(Hook.LateUpdate, frame);
        _worldStep?.Publish(_world);
        _output?.Ask(frame);
    }

    // Call it on the render thread. A render frame has no messages.
    public void Render(in Frame frame)
    {
        _renderSteps.Pump(frame, _graph);
        if (_gpuProvider is not null)
            RunHook(Hook.Present, frame, _gpuProvider);

        // Without a GPU provider, nothing presents what the gems recorded, so it goes.
        _graph.Finish();
    }

    [ConsoleQuery("gems", "Prints each gem that the run started, with its version, its author and what it provides")]
    public JsonObject DescribeGems() => new() { ["gems"] = _started.DeepClone() };

    // The renderers forget what they keep, the next frame unloads what the world does not use on the GPU, and the
    // world frees what it holds and does not use.
    [ConsoleCommand(
        "flush",
        "Forgets what the renderers keep from the frames before, and frees the memory that the run holds and does not use"
    )]
    public Task FlushAsync()
    {
        _graph.Gpu?.Flush();
        _worldStep?.UnloadUnused();

        return _world.FlushAsync(CancellationToken.None);
    }

    // Stop the render thread first, so that the gems end on the thread that is the render thread from then on.
    protected override void OnDispose()
    {
        for (int i = _loaded.Count - 1; i >= 0; i--)
        {
            Log.Info($"Unloading {_loaded[i].Name}.");
            _loaded[i].Ends.Dispose();
        }

        _loaded.Clear();
    }

    // A step of Core's that renders as a gem's part does: the world, which also holds a domain's loading, the views,
    // which the renderers draw, and the output, which shows the pictures that they hand it.
    private T? MakeStep<T>(IServiceProvider provider, string failure)
        where T : class
    {
        T step;
        try
        {
            step = provider.GetRequiredService<T>();
        }
        catch (InvalidOperationException ex)
        {
            Log.Error($"{failure}: {ex.Message}");

            return null;
        }

        if (step is IDisposable disposable)
            Track(disposable);

        Track(_renderSteps.Register(step));

        return step;
    }

    // A gem that throws leaves the frame.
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

    private void RunHook(Hook hook, in Frame frame)
    {
        foreach (LoadedGem gem in _loaded)
        {
            RunHook(hook, frame, gem);
        }
    }

    // The hooks of IGem, and Present, which is the GPU provider's alone.
    private enum Hook : byte
    {
        Update,
        FixedUpdate,
        LateUpdate,
        Present,
    }

    // Ends holds what ends with the gem, last added first: the subscriptions of its parts, then its code, then the gem.
    private sealed record LoadedGem(IGem Instance, List<object> Parts, string Name, Subscriptions Ends)
    {
        // The gem threw in a hook and no longer runs, but it still ends with the others.
        public bool HasFailed { get; set; }
    }
}
