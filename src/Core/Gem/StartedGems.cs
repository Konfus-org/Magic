using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using Magic.CLI;
using Magic.Debugging;
using Magic.Ecs;
using Magic.Files;
using Magic.Graphics.Output;
using Magic.Graphics.Steps;
using Magic.Media;
using Magic.Media.Pipeline;
using Magic.Projects;
using Magic.Scripting;
using Magic.Setting;
using Magic.Utils;
using Magic.Worlds;

namespace Magic.Gem;

// The gems of a run that started: each part of each gem is made, and what a gem declares is registered where it goes.
//
// A gem that cannot be started is logged, and the others go on without it. Core is made as the first gem, and the run
// does not start without it. Disposing it ends the run of the gems, their services with them.
internal sealed class StartedGems : IDisposable
{
    private readonly GemRegistry _registry;

    private readonly Services _services;

    private readonly Settings _settings;

    private readonly Commands _commands;

    private readonly ScriptTypes _scriptTypes;

    private readonly DebugViews _debugViews;

    private readonly RenderSteps _renderSteps;

    private readonly Log _log;

    // In the order that they were made.
    private readonly List<LoadedGem> _started = [];

    // The run makes Core first, then the gems in the order of the project, then the CLI and the renderer. A part that
    // another part takes is made before it.
    internal StartedGems(
        GemRegistry registry,
        LoadedGem core,
        IReadOnlyList<LoadedGem> gems,
        LoadedGem cli,
        LoadedGem rendering,
        Services services,
        Settings settings,
        Commands commands,
        Assets assets,
        ComponentTypes componentTypes,
        ScriptTypes scriptTypes,
        DebugViews debugViews,
        RenderSteps renderSteps,
        Project? project,
        Log log
    )
    {
        _registry = registry;
        _services = services;
        _settings = settings;
        _commands = commands;
        _scriptTypes = scriptTypes;
        _debugViews = debugViews;
        _renderSteps = renderSteps;
        _log = log;

        // For the query that names the gems of the run.
        registry.EndWithRun(services.Add(this));

        // The project's folder comes first, as the first winning a path two directories have, with its asset paths
        // under the project's name.
        if (project is { } opened)
            assets.AddDirectory(IFileSystem.GetParent(opened.Path), opened.Name);

        // A gem's asset directory, asset types and components register now, before any part of a gem is made, so a
        // constructor finds them. Core's own directory and asset types are there from the start.
        core.Components = RegisterComponents(core, assets, componentTypes);
        foreach (LoadedGem gem in gems)
        {
            if (gem.Resources is { } resources)
                assets.AddDirectory(resources, gem.Name);

            registry.EndWithRun(assets.RegisterTypes(gem.Name, gem.Registration.AssetTypes));
            gem.Components = RegisterComponents(gem, assets, componentTypes);
        }

        // A constructor may load an asset of a type that a part made after it reads. Core's renderer is made after
        // the gems, as it needs the GPU that one of them provides.
        using (assets.ExpectImporters())
        {
            CreateParts(core);
            foreach (LoadedGem gem in gems)
            {
                CreateParts(gem);
            }

            CreateParts(cli);
            if (registry.HasGpu)
                CreateParts(rendering);
        }

        // The run cannot go on without a part of Core.
        if (core.HasFailed || cli.HasFailed || rendering.HasFailed)
            throw new InvalidOperationException("Core was not started, so the run cannot start.");

        // The world gets the hooks of each gem that was made. Once every gem renders, a gem that must take what no
        // listed gem makes does not render until a gem that makes it registers, so it holds no domain's loading back
        // either.
        SaveHooks = [.. _started.SelectMany(static gem => gem.SaveHooks)];
        LoadingHooks =
        [
            .. _started
                .Where(static gem => !gem.Steps.Any(static step => step.Missing is not null))
                .SelectMany(static gem => gem.LoadingHooks),
        ];

        // Each sink of the gems has the lines from before it was made.
        log.DropKeptLines();

        // Each gem has its settings now, so a value of the command line that none of them took has no setting.
        settings.ReportUnknownKeys();
    }

    // Each gem that the run started, in the order that the gems were made.
    internal IReadOnlyList<LoadedGem> Started => _started;

    internal ImmutableArray<IHookIntoWorldSave> SaveHooks { get; }

    internal ImmutableArray<IHookIntoDomainLoading> LoadingHooks { get; }

    public void Dispose() => _registry.Dispose();

    // Registers the components of the gem, each with the id of its asset: the file with the name of its struct. A
    // component with no such file is an error, and it is in no file.
    private Subscription RegisterComponents(LoadedGem gem, Assets assets, ComponentTypes componentTypes) =>
        componentTypes.Register(
            gem.Registration.ComponentTypes.Select(type =>
            {
                string file = $"{type.Name}.cs";
                ImmutableArray<IndexedFile> found = assets.FindFiles<Component>(file);
                if (found.Length == 1)
                    return (type, (ulong?)found[0].Id);

                string why =
                    found.Length == 0
                        ? $"no asset directory has a {file} with a .meta of the type {nameof(Component)}"
                        : $"more than one asset is a {file}: {string.Join(" and ", found.Select(one => one.Path))}";
                _log.Error($"No file can name the component {type.Name} of {gem.Name}: {why}.");

                return (type, null);
            })
        );

    // Makes each part of the gem that no other part asked for yet, and sets up what the gem runs each frame.
    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "Whatever a part's constructor throws is logged, and its gem does not start; the others go on."
    )]
    private void CreateParts(LoadedGem gem)
    {
        GemRegistration registration = gem.Registration;
        try
        {
            foreach (StoredSettings stored in registration.StoredSettings)
            {
                _ = _services.Find(stored.Type);
            }

            foreach (ProvidedPart part in registration.Parts)
            {
                _ = _services.Find(part.Type);
            }

            foreach (Func<Services, Settings, Subscription> register in registration.PartSettings)
            {
                _registry.EndWithRun(register(_services, _settings));
            }

            gem.Hooks = registration
                .Hooks.GroupBy(static hook => hook.Kind, hook => hook.Create(_services))
                .ToDictionary(static kind => kind.Key, static kind => kind.ToImmutableArray());
            gem.Steps = [.. registration.Steps.Select(step => step(_services))];
            DebugView[] views = [.. registration.DebugViews.Select(create => create(_services))];
            Command[] commands = [.. registration.Commands.Select(create => create(_services))];
            _registry.EndWithRun(_debugViews.Register(views));
            _registry.EndWithRun(_commands.Register(gem.Name, commands));
        }
        catch (Exception ex)
        {
            _registry.Fail(gem, ex);

            return;
        }

        if (gem.HasFailed)
            return;

        _registry.EndWithRun(gem.Components);
        _registry.EndWithRun(
            _scriptTypes.Register(gem.Name, registration.ScriptTypes.Select(create => create(_services)))
        );

        // A gem that makes what another makes, or closes a cycle, renders nothing; the others go on.
        try
        {
            _registry.EndWithRun(_renderSteps.Register(gem.Steps));
        }
        catch (InvalidOperationException ex)
        {
            _log.Error($"Gem {gem.Name} renders nothing: {ex.Message}");
        }

        _started.Add(gem);

        string what = gem.Description.Length > 0 ? $": {gem.Description}" : ".";
        _log.Info($"Started {gem.Name} {gem.Version.ToString(3)} by {gem.Author}{what}");
    }
}
