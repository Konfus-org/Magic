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
    private readonly GemServices _provided;

    private readonly Services _services;

    private readonly Settings _settings;

    private readonly Commands _commands;

    private readonly ScriptTypes _scriptTypes;

    private readonly DebugViews _debugViews;

    private readonly RenderSteps _renderSteps;

    private readonly Log _log;

    // In the order that they were made.
    private readonly List<StartedGem> _started = [];

    // The gems are made in the order of the project. A part that another part takes is made before it.
    internal StartedGems(
        GemServices provided,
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
        _provided = provided;
        _services = services;
        _settings = settings;
        _commands = commands;
        _scriptTypes = scriptTypes;
        _debugViews = debugViews;
        _renderSteps = renderSteps;
        _log = log;

        // For the query that names the gems of the run.
        provided.EndWithRun(services.Add(this));

        // The project's folder comes first, as the first winning a path two directories have, with its asset paths
        // under the project's name.
        if (project is { } opened)
            assets.AddDirectory(IFileSystem.GetParent(opened.Path), opened.Name);

        // A gem's asset directory, asset types and components register now, before any part of a gem is made, so a
        // constructor finds them. Core's own are there from the start.
        foreach (StartedGem gem in provided.Gems)
        {
            if (gem.Registered.Resources is { } resources)
                assets.AddDirectory(resources, gem.Name);

            provided.EndWithRun(assets.RegisterTypes(gem.Name, gem.Given.AssetTypes));
            gem.Components = componentTypes.Register(gem.Name, gem.Given.ComponentTypes);
        }

        // A constructor may load an asset of a type that a part made after it reads. Core's renderer is made after
        // the gems, as it needs the GPU that one of them provides.
        using (assets.ExpectImporters())
        {
            CreateParts(provided.Core);
            foreach (StartedGem gem in provided.Gems)
            {
                CreateParts(gem);
            }

            CreateParts(provided.Cli);
            if (provided.HasGpu)
                CreateParts(provided.Rendering);
        }

        // The run cannot go on without a part of Core.
        if (provided.Core.HasFailed || provided.Cli.HasFailed || provided.Rendering.HasFailed)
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
    internal IEnumerable<RegisteredGem> Started => _started.Select(static gem => gem.Registered);

    // The same gems with what each runs in a frame, for the frame hooks.
    internal IReadOnlyList<StartedGem> Gems => _started;

    internal ImmutableArray<IHookIntoWorldSave> SaveHooks { get; }

    internal ImmutableArray<IHookIntoDomainLoading> LoadingHooks { get; }

    public void Dispose() => _provided.Dispose();

    // Makes each part of the gem that no other part asked for yet, and sets up what the gem runs each frame.
    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "Whatever a part's constructor throws is logged, and its gem does not start; the others go on."
    )]
    private void CreateParts(StartedGem gem)
    {
        GemDescription given = gem.Given;
        try
        {
            foreach (StoredSettings stored in given.StoredSettings)
            {
                _ = _services.Find(stored.Type);
            }

            foreach (ProvidedPart part in given.Parts)
            {
                _ = _services.Find(part.Type);
            }

            foreach (Func<Services, Settings, Subscription> register in given.PartSettings)
            {
                _provided.EndWithRun(register(_services, _settings));
            }

            gem.Hooks = given
                .Hooks.GroupBy(static hook => hook.Kind, hook => hook.Create(_services))
                .ToDictionary(static kind => kind.Key, static kind => kind.ToImmutableArray());
            gem.Steps = [.. given.Steps.Select(step => step(_services))];
            DebugView[] views = [.. given.DebugViews.Select(create => create(_services))];
            Command[] commands = [.. given.Commands.Select(create => create(_services))];
            _provided.EndWithRun(_debugViews.Register(views));
            _provided.EndWithRun(_commands.Register(gem.Name, commands));
        }
        catch (Exception ex)
        {
            _provided.Fail(gem, ex);

            return;
        }

        if (gem.HasFailed)
            return;

        _provided.EndWithRun(gem.Components);
        _provided.EndWithRun(_scriptTypes.Register(gem.Name, given.ScriptTypes.Select(create => create(_services))));

        // A gem that makes what another makes, or closes a cycle, renders nothing; the others go on.
        try
        {
            _provided.EndWithRun(_renderSteps.Register(gem.Steps));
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
