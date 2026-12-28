using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using Magic.CLI;
using Magic.Debugging;
using Magic.Ecs;
using Magic.Files;
using Magic.Graphics.Api;
using Magic.Graphics.Graph;
using Magic.Graphics.Output;
using Magic.Media;
using Magic.Media.Pipeline;
using Magic.Platform;
using Magic.Scripting;
using Magic.Setting;
using Magic.Utils;
using Magic.Worlds;

namespace Magic.Gem;

/// <summary>
/// The gems of a run: it makes them in their order, runs their hooks each frame, and ends them when it is disposed.
/// </summary>
/// <remarks>
/// A gem that cannot be started is logged, and the others go on without it. A gem that throws in a hook leaves the
/// frame. The app makes Core's parts before the gems. What Core still describes as a gem describes itself is made as
/// the first gem, and the run does not start without it.
/// </remarks>
internal sealed class Gems : Disposable
{
    // In the order that they were made.
    private readonly List<StartedGem> _started = [];

    private readonly RenderSteps _renderSteps;

    private readonly RenderGraph _graph;

    private readonly DebugViews _debugViews;

    private readonly Metrics _metrics;

    private readonly TimeProvider _time;

    private readonly Log _log;

    // The gems are made in the order of the list. A part that another part takes is made before it.
    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "Whatever a part's constructor throws is logged, and its gem does not start; the others go on."
    )]
    internal Gems(IReadOnlyList<RegisteredGem> registeredGems, App app)
    {
        _log = app.Log;
        _graph = app.RenderGraph;
        _debugViews = app.DebugViews;
        _metrics = app.Metrics;
        _time = app.Time;
        _renderSteps = app.RenderSteps;

        // A gem takes what it needs from the services, so each named part of the app is there too.
        Services services = app.Services;
        services.Add(app);
        services.Add(app.Process);
        services.Add(app.Log);
        services.Add(app.Time);
        services.Add(app.Files);
        services.Add(app.Folders);
        services.Add(app.Assert);
        services.Add(app.Terminal);
        services.Add(app.Metrics);
        services.Add(app.MetricsSampler);
        services.Add(app.Events);
        services.Add(app.Threads);
        services.Add(app.Handles);
        services.Add(app.ComponentTypes);
        services.Add(app.TagNames);
        services.Add(app.MaterialSets);
        services.Add(app.ScriptValueSets);
        services.Add(app.Json);
        services.Add(app.Settings);
        services.Add(app.AssetCache);
        services.Add(app.Assets);
        services.Add(app.World);
        services.Add(app.RenderState);
        services.Add(app.RenderGraph);
        services.Add(app.Frames);
        services.Add(app.DebugViews);
        services.Add(app.ScriptTypes);
        services.Add(app.Commands);

        // For the query that names the gems of the run.
        services.Add(this);

        // The parts and settings that Core and each gem describe join the services, to be made when first asked for.
        // Core's renderer is made after the gems, as it needs the GPU that one of them provides.
        Settings settings = app.Settings;
        Assets assets = app.Assets;
        HashSet<object> taken = [with(ReferenceEqualityComparer.Instance)];
        StartedGem core = new(Registration.Core);
        StartedGem coreCli = new(Registration.CLI);
        StartedGem coreRendering = new(Registration.Rendering);
        Provide(core);
        Provide(coreCli);
        Provide(coreRendering);
        ComponentTypes componentTypes = app.ComponentTypes;
        ScriptTypes scriptTypes = app.ScriptTypes;

        List<StartedGem> gems = [];
        foreach (RegisteredGem registered in registeredGems)
        {
            if (FindClash(services, registered) is { } clash)
            {
                _log.Error(clash);

                continue;
            }

            StartedGem gem = new(registered);
            Provide(gem);
            gems.Add(gem);
        }

        // The project's folder comes first, as the first winning a path two directories have, with its asset paths
        // under the project's name.
        if (app.Project is { } project)
            assets.AddDirectory(IFileSystem.GetParent(project.Path), project.Name);

        // A gem's asset directory, asset types and components register now, before any part of a gem is made, so a
        // constructor finds them. Core's own are there from the start.
        foreach (StartedGem gem in gems)
        {
            if (gem.Registered.Resources is { } resources)
                assets.AddDirectory(resources, gem.Name);

            Track(assets.RegisterTypes(gem.Name, gem.Given.AssetTypes));
            gem.Components = componentTypes.Register(gem.Name, gem.Given.ComponentTypes);
        }

        // A constructor may load an asset of a type that a part made after it reads.
        Subscription importersWait = assets.ExpectImporters();

        // The world is made before the gems. It took the ECS and the save serializer of the gems when it was made
        // after them, so they are still made first, before a part that uses the world.
        try
        {
            _ = services.Find<IEcs>();
            _ = services.Find<ISaveSerializer>();
        }
        catch (InvalidOperationException ex)
        {
            Fail(core, ex);
        }

        CreateParts(core);
        foreach (StartedGem gem in gems)
        {
            CreateParts(gem);
        }

        CreateParts(coreCli);
        if (taken.Any(static part => part is IGraphicsApi))
            CreateParts(coreRendering);

        importersWait.Dispose();

        // The run cannot go on without a part of Core.
        if (core.HasFailed || coreCli.HasFailed || coreRendering.HasFailed)
            throw new InvalidOperationException("Core was not started, so the run cannot start.");

        // The world gets the hooks of each gem that was made. Once every gem renders, a gem that must take what no
        // listed gem makes does not render until a gem that makes it registers, so it holds no domain's loading back
        // either.
        World world = app.World;
        world.SaveHooks = [.. _started.SelectMany(static gem => gem.SaveHooks)];
        world.LoadingHooks =
        [
            .. _started
                .Where(static gem => !gem.Steps.Any(static step => step.Missing is not null))
                .SelectMany(static gem => gem.LoadingHooks),
        ];

        // Each sink of the gems has the lines from before it was made.
        _log.DropKeptLines();

        // Adds what gem makes to the services: each part, and its settings with their defaults and overrides.
        void Provide(StartedGem gem)
        {
            foreach (ProvidedPart part in gem.Given.Parts)
            {
                services.Add(part.Type, gem.Name, parts => CreatePart(gem, part, parts));
            }

            foreach (StoredSettings stored in gem.Given.StoredSettings)
            {
                services.Add(
                    stored.Type,
                    gem.Name,
                    parts =>
                    {
                        (object made, Subscription registered) = stored.Register(settings);
                        Track(registered);

                        return made;
                    }
                );
            }
        }

        // Makes a part when it is first asked for, and gives Core what the part is. A part that cannot be made fails
        // its gem, and the part that asked for it.
        object CreatePart(StartedGem gem, ProvidedPart part, Services parts)
        {
            if (gem.HasFailed)
                throw new InvalidOperationException($"it needs {gem.Name}, which was not started.");

            object made;
            try
            {
                made = part.Create(parts);
            }
            catch (Exception ex)
            {
                Fail(gem, ex);

                throw new InvalidOperationException($"it needs {gem.Name}, which was not started.");
            }

            Take(gem, made);

            return made;
        }

        // What Core does with a part, by what the part is. It ends in reverse order when the run ends: what Core took
        // of the part, then the part. A part that is provided as two types is taken one time.
        void Take(StartedGem gem, object part)
        {
            if (!taken.Add(part))
                return;

            if (part is ILogSink sink)
                app.LogSinks.Add(sink);
            else
                Track(() => (part as IDisposable)?.Dispose());

            if (part is IEcs ecs)
                app.World.ProvidedEcs = ecs;

            if (part is ISaveSerializer serializer)
                app.World.SaveSerializer = serializer;

            if (part is IPlatform platform)
                Platform = platform;

            // A headless run has no window.
            if (part is IWindow window && !app.IsHeadless)
                app.Window = window;

            if (part is IAssetImporter importer)
                Track(importer.RegisterWith(assets));

            if (part is IAssetExporter exporter)
                Track(exporter.RegisterWith(assets));

            if (part is IAssetGenerator generator)
                Track(generator.RegisterWith(assets));

            if (part is IHookIntoWorldSave saveHooks)
                gem.SaveHooks.Add(saveHooks);

            if (part is IHookIntoDomainLoading loadingHooks)
                gem.LoadingHooks.Add(loadingHooks);
        }

        // A missing part, a gem it needs that was not started, or a part that can't start says why in the message;
        // anything else is a bug in the gem, and its stack says where.
        void Fail(StartedGem gem, Exception ex)
        {
            if (gem.HasFailed)
                return;

            string why = ex is InvalidOperationException ? ex.Message : ex.ToString();
            _log.Error($"Gem {gem.Name} was not started: {why}");
            gem.HasFailed = true;
            gem.Components.Dispose();
        }

        // Makes each part of gem that no other part asked for yet, and sets up what the gem runs each frame.
        void CreateParts(StartedGem gem)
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

                gem.Hooks = given
                    .Hooks.GroupBy(static hook => hook.Kind, hook => hook.Create(services))
                    .ToDictionary(static kind => kind.Key, static kind => kind.ToImmutableArray());
                gem.Steps = [.. given.Steps.Select(step => step(services))];
                DebugView[] views = [.. given.DebugViews.Select(create => create(services))];
                Command[] commands = [.. given.Commands.Select(create => create(services))];
                Track(_debugViews.Register(gem.Name, views));
                Track(app.Commands.Register(gem.Name, commands));
            }
            catch (Exception ex)
            {
                Fail(gem, ex);

                return;
            }

            if (gem.HasFailed)
                return;

            Track(gem.Components);
            Track(scriptTypes.Register(gem.Name, given.ScriptTypes.Select(create => create(services))));

            // A gem that makes what another makes, or closes a cycle, renders nothing; the others go on.
            try
            {
                Track(_renderSteps.Register(gem.Steps));
            }
            catch (InvalidOperationException ex)
            {
                _log.Error($"Gem {gem.Name} renders nothing: {ex.Message}");
            }

            _started.Add(gem);

            RegisteredGem registered = gem.Registered;
            string what = registered.Description.Length > 0 ? $": {registered.Description}" : ".";
            _log.Info($"Started {gem.Name} {registered.Version.ToString(3)} by {registered.Author}{what}");
        }
    }

    // Each gem that the run started, in the order that the gems were made. Read it when each gem is made.
    internal IEnumerable<RegisteredGem> Started => _started.Select(static gem => gem.Registered);

    // Pumps the OS events on the platform thread while the run lasts, or null when no gem provides it.
    internal IPlatform? Platform { get; private set; }

    // The update hooks run on the game thread, on each gem still in the frame, in the order that they were made.
    internal void Update(in Frame frame) => RunHook(Metrics.Hook.Update, frame);

    internal void FixedUpdate(in Frame frame) => RunHook(Metrics.Hook.FixedUpdate, frame);

    // The render thread schedules the parts that record this frame's GPU work.
    internal void Render(in Frame frame)
    {
        _renderSteps.Run(frame, _graph, _debugViews.ShownView);
        GpuCommands commands = _graph.Finish();
        _graph.Gpu?.Present(commands);
    }

    // After the gems' late hooks, the world as they left it goes to the render thread.
    internal void LateUpdate(in Frame frame) => RunHook(Metrics.Hook.LateUpdate, frame);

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

    // Runs the hook on each gem still in the frame. A gem that throws leaves the frame.
    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "Whatever a gem throws, it is logged and the gem leaves the frame; the others go on."
    )]
    private void RunHook(Metrics.Hook hook, in Frame frame)
    {
        foreach (StartedGem gem in _started)
        {
            if (gem.HasFailed || !gem.Hooks.TryGetValue(hook, out ImmutableArray<FrameHook> hooks))
                continue;

            long start = _metrics.HookDurations.Start(_time);
            try
            {
                foreach (FrameHook run in hooks)
                {
                    run(in frame);
                }
            }
            catch (Exception ex)
            {
                _log.Error($"Gem {gem.Name} failed in {hook} and stops running: {ex}");
                gem.HasFailed = true;
            }

            _metrics.HookDurations.RecordSince(
                start,
                _time,
                new KeyValuePair<string, object?>(Metrics.GemNameTag, gem.Name),
                new KeyValuePair<string, object?>(Metrics.HookTag, Metrics.GetHookName(hook))
            );
        }
    }

    // A gem of the run from its registration to its end.
    private sealed class StartedGem(RegisteredGem registered)
    {
        public RegisteredGem Registered => registered;

        public string Name => registered.Name;

        public GemDescription Given => registered.Given;

        // What it runs each frame, by the kind of hook, each kind in the order of its calls.
        public Dictionary<Metrics.Hook, ImmutableArray<FrameHook>> Hooks { get; set; } = [];

        // The render steps that it registered.
        public ImmutableArray<RenderStep> Steps { get; set; } = [];

        // The parts that hook into the loading of a domain, which register when every gem renders.
        public List<IHookIntoDomainLoading> LoadingHooks { get; } = [];

        // The parts that hook into a save of the world, which register when every gem is made.
        public List<IHookIntoWorldSave> SaveHooks { get; } = [];

        // Its components stay registered until it ends, or until it fails to start. Core's own are never removed.
        public Subscription Components { get; set; } = new(static () => { });

        // A part of it was not made, or it threw in a hook and no longer runs. Its made parts still end with the
        // others.
        public bool HasFailed { get; set; }
    }
}
