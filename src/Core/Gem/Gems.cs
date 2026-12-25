using System.Collections.Immutable;
using System.CommandLine;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using Magic.Debugging;
using Magic.Ecs;
using Magic.Files;
using Magic.Graphics.Api;
using Magic.Graphics.Graph;
using Magic.Graphics.Output;
using Magic.Graphics.Steps;
using Magic.Media;
using Magic.Media.Pipeline;
using Magic.Platform;
using Magic.Scripting;
using Magic.Setting;
using Magic.Utils;
using Magic.Worlds;

namespace Magic.Gem;

/// <summary>
/// A gem that the run started, with the names of the types that it provides.
/// </summary>
public sealed record StartedGem(string Name, Version Version, string Author, ImmutableArray<string> Provides);

/// <summary>
/// The gems of a run: it makes them in their order, runs their hooks each frame, and ends them when it is disposed.
/// </summary>
/// <remarks>
/// A gem that cannot be made is logged, and the others go on without it. A gem that throws in a hook leaves the frame.
/// Core is made as the first gem, and the run does not start without it. The host disposes it at the end of the run. A
/// gem only reads it.
/// </remarks>
public sealed class Gems : Disposable
{
    // In the order that they were made.
    private readonly List<LoadedGem> _loaded = [];

    private readonly RenderSteps _renderSteps;

    private readonly RenderGraph _graph;

    private readonly DebugViews _debugViews;

    private readonly Metrics _metrics;

    private readonly Log _log;

    private readonly List<Command> _commands = [];

    // The gems are made in the order of the list. A part that another part takes is made before it.
    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "Whatever a part's constructor throws, it is logged and its gem is not made; the others go on."
    )]
    internal Gems(IReadOnlyList<RegisteredGem> registeredGems, Services services)
    {
        // Tracked first, so it runs last as the run ends: a log sink ends after each other part, so that it gets each
        // line of its run. In the same step, the log starts to keep the lines for the sinks of the next run.
        _log = services.Get<Log>();
        List<(ILogSink Sink, Subscription Registered)> sinks = [];
        Track(() =>
        {
            _log.KeepLines(sinks.Select(static sink => sink.Registered));
            for (int i = sinks.Count - 1; i >= 0; i--)
            {
                (sinks[i].Sink as IDisposable)?.Dispose();
            }
        });

        // The parts and settings of Core and of each gem join the services, to be made when first asked for. Core's
        // come first, so they end last. Its renderer is made after the gems, as it needs the GPU that one of them
        // provides.
        Settings settings = services.Get<Settings>();
        HashSet<object> taken = [with(ReferenceEqualityComparer.Instance)];
        LoadedGem core = new(Registration.Core);
        LoadedGem coreRendering = new(Registration.Rendering);
        Provide(core);
        Provide(coreRendering);
        _graph = services.Get<RenderGraph>();
        _debugViews = services.Get<DebugViews>();
        _metrics = services.Get<Metrics>();
        _renderSteps = new(services.Get<RenderState>(), _metrics);
        ComponentDefinitions components = services.Get<ComponentDefinitions>();
        Scripts scripts = services.Get<Scripts>();

        // For a gem that reads what the others gave, as the Cli gem does.
        services.Add(this);

        List<LoadedGem> gems = [];
        foreach (RegisteredGem registered in registeredGems)
        {
            if (FindClash(services, registered) is { } clash)
            {
                _log.Error(clash);

                continue;
            }

            LoadedGem gem = new(registered);
            Provide(gem);
            gems.Add(gem);
        }

        // The JSON dialect of the run reads the types of each gem and never changes, so what it is made from joins the
        // services here: after the last gem, and before the first part that reads a file.
        services.Add(new JsonContexts([.. core.Given.Contexts, .. gems.SelectMany(static gem => gem.Given.Contexts)]));

        // The project's folder comes first, as the first winning a path two directories have, with its asset paths
        // under the project's name.
        Assets assets = services.Get<Assets>();
        if (services.Get<App>().Project is { } project)
            assets.AddDirectory(IFileSystem.GetParent(project.Path), project.Name);

        // A gem's asset directory, asset types and components register now, before any part of a gem is made, so a
        // constructor finds them. Core's own are there from the start.
        foreach (LoadedGem gem in gems)
        {
            if (gem.Registered.Resources is { } resources)
                assets.AddDirectory(resources, gem.Name);

            Track(assets.RegisterTypes(gem.Name, gem.Given.AssetTypes));
            gem.Components = components.Register(gem.Name, gem.Given.Components);
        }

        // A constructor may load an asset of a type that a part made after it reads.
        Subscription importersWait = assets.ExpectImporters();
        CreateParts(core);
        foreach (LoadedGem gem in gems)
        {
            CreateParts(gem);
        }

        if (taken.Any(static part => part is IGraphicsApi))
            CreateParts(coreRendering);

        importersWait.Dispose();

        // The run cannot go on without a part of Core.
        if (core.HasFailed || coreRendering.HasFailed)
            throw new InvalidOperationException("Core was not made, so the run cannot start.");

        // The world gets the hooks of each gem that was made. Once every gem renders, a gem that must take what no
        // listed gem makes does not render until a gem that makes it registers, so it holds no domain's loading back
        // either.
        World world = services.Get<World>();
        world.SaveHooks = [.. _loaded.SelectMany(static gem => gem.SaveHooks)];
        world.LoadingHooks =
        [
            .. _loaded
                .Where(static gem => !gem.Steps.Any(static step => step.Missing is not null))
                .SelectMany(static gem => gem.LoadingHooks),
        ];

        All =
        [
            .. _loaded.Select(static gem => new StartedGem(
                gem.Name,
                gem.Registered.Version,
                gem.Registered.Author,
                [.. gem.Given.Parts.Select(static part => Services.FormatName(part.Type))]
            )),
        ];

        // Each sink of the gems has the lines from before it was made.
        _log.DropKeptLines();

        // Adds what gem makes to the services: each part, and its settings with their defaults and overrides.
        void Provide(LoadedGem gem)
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
                        (object made, Subscription registered) = stored.Register(settings, parts.Get<JsonDialect>());
                        Track(registered);

                        return made;
                    }
                );
            }
        }

        // Makes a part when it is first asked for, and gives Core what the part is. A part that cannot be made fails
        // its gem, and the part that asked for it.
        object CreatePart(LoadedGem gem, ProvidedPart part, Services parts)
        {
            if (gem.HasFailed)
                throw new InvalidOperationException($"it needs {gem.Name}, which was not made.");

            object made;
            try
            {
                made = part.Create(parts);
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

            if (part is ILogSink sink)
                sinks.Add((sink, _log.Register(sink)));
            else
                Track(() => (part as IDisposable)?.Dispose());

            if (part is IPlatform platform)
                Platform = platform;

            // A headless run has no window. The window is the gem's, which can't unload while the app holds it.
            if (part is IWindow window && services.Get<App>() is { IsHeadless: false } windowed)
            {
                windowed.Window = window;
                Track(() => windowed.Window = null);
            }

            if (part is IAssetImporter importer)
                Track(importer.RegisterWith(services.Get<Assets>()));

            if (part is IAssetExporter exporter)
                Track(exporter.RegisterWith(services.Get<Assets>()));

            if (part is IAssetGenerator generator)
                Track(generator.RegisterWith(services.Get<Assets>()));

            if (part is IHookIntoWorldSave saveHooks)
                gem.SaveHooks.Add(saveHooks);

            if (part is IHookIntoDomainLoading loadingHooks)
                gem.LoadingHooks.Add(loadingHooks);
        }

        // A missing part, a gem it needs that wasn't made, or a part that can't start says why in the message; anything
        // else is a bug in the gem, and its stack says where.
        void Fail(LoadedGem gem, Exception ex)
        {
            if (gem.HasFailed)
                return;

            string why = ex is InvalidOperationException ? ex.Message : ex.ToString();
            _log.Error($"Gem {gem.Name} was not made: {why}");
            gem.HasFailed = true;
            gem.Components.Dispose();
        }

        // Makes each part of gem that no other part asked for yet, and sets up what the gem runs each frame.
        void CreateParts(LoadedGem gem)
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
                foreach (Func<Services, DebugView> view in given.DebugViews)
                {
                    Track(_debugViews.Register(view(services)));
                }

                foreach (Func<Services, Command> make in given.Commands)
                {
                    _commands.Add(make(services));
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
            Track(scripts.Register(gem.Name, given.Scripts));

            // A gem that makes what another makes, or closes a cycle, renders nothing; the others go on.
            try
            {
                Track(_renderSteps.Register(gem.Steps));
            }
            catch (InvalidOperationException ex)
            {
                _log.Error($"Gem {gem.Name} renders nothing: {ex.Message}");
            }

            _loaded.Add(gem);

            RegisteredGem registered = gem.Registered;
            string what = registered.Description.Length > 0 ? $": {registered.Description}" : string.Empty;
            _log.Info($"Gem {gem.Name} {registered.Version.ToString(3)} by {registered.Author} started{what}");
        }
    }

    /// <summary>
    /// Each gem that the run started, in the order that the gems were made.
    /// </summary>
    /// <remarks>
    /// The list is whole when each gem is made, so read it in a hook and not in a constructor. It does not change after
    /// that, so any thread can read it.
    /// </remarks>
    public ImmutableArray<StartedGem> All { get; private set; } = [];

    /// <summary>
    /// The CLI commands that the gems gave, in the order that the gems were made.
    /// </summary>
    /// <remarks>
    /// The list is whole when each gem is made, so read it in a hook and not in a constructor. Only the game thread
    /// uses the commands. A run with no Cli gem keeps them and runs none.
    /// </remarks>
    public IReadOnlyList<Command> Commands => _commands;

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
        foreach (LoadedGem gem in _loaded)
        {
            if (gem.HasFailed || !gem.Hooks.TryGetValue(hook, out ImmutableArray<FrameHook> hooks))
                continue;

            long start = _metrics.HookDurations.Start();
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
                new KeyValuePair<string, object?>(Metrics.GemNameTag, gem.Name),
                new KeyValuePair<string, object?>(Metrics.HookTag, Metrics.GetHookName(hook))
            );
        }
    }

    // A gem of the run from its registration to its end.
    private sealed class LoadedGem(RegisteredGem registered)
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

        // Its components stay registered until it ends, or until it is not made. Core's own are never removed.
        public Subscription Components { get; set; } = new(static () => { });

        // A part of it was not made, or it threw in a hook and no longer runs. Its made parts still end with the
        // others.
        public bool HasFailed { get; set; }
    }
}
