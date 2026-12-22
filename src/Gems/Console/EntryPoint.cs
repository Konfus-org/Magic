using System.Collections.Concurrent;
using System.CommandLine;
using Magic.CommandLine.Commands;
using Magic.Debugging;
using Magic.Events;
using Magic.Files;
using Magic.Graphics;
using Magic.Media;
using Magic.Projects;
using Magic.Threading;
using Magic.Utils;
using Magic.Worlds;
using GemServices = Magic.Projects.Services;
using RuntimeCommands = Magic.CommandLine.Services.Commands;

namespace Magic.CommandLine;

/// <summary>
/// The console: the commands that a person types or pipes in, run against the <see cref="App"/>.
/// </summary>
/// <remarks>
/// The host reads the command line that Magic starts with. The console runs the lines that come after it, and holds
/// them until the world has started.
/// </remarks>
public sealed class EntryPoint : IGem, IConsole
{
    /// <summary>
    /// <c>query</c>, which takes the subjects that the gems add.
    /// </summary>
    private readonly Command _query;

    /// <summary>
    /// The <c>--out</c> option of <c>query</c>, which a subject that a gem adds reads as Magic's own do.
    /// </summary>
    private readonly Option<string> _queryOutput = QueryCommand.CreateOutput();

    private readonly App _app;

    private readonly ITerminal _terminal;

    private readonly RuntimeCommands _commands;

    // The lines that another gem sends, which run before the typed lines.
    private readonly ConcurrentQueue<string> _sent = new();

    internal EntryPoint(GemServices services)
    {
        _app = services.Get<App>();
        _terminal = services.Get<ITerminal>();
        DebugSettings debug = services.Get<DebugSettings>();
        Settings settings = services.Get<Settings>();
        IFileSystem files = services.Get<IFileSystem>();
        EventCoordinator events = services.Get<EventCoordinator>();
        Threads threads = services.Get<Threads>();
        Rendering rendering = services.Get<Rendering>();
        Assets assets = services.Get<Assets>();
        World world = services.Get<World>();
        IProgress<LoadProgress> progress = _terminal.Progress;

        SettingsQuery settingsQuery = new(settings);
        _query = QueryCommand.Create(_app, settings, settingsQuery, files, world, _queryOutput, _terminal);

        // The root holds the commands that others go under, and the options that set how the app runs, which a typed
        // line can give without its leading --.
        RootCommand root = new("The Magic console.") { Subcommands = { _query } };
        foreach (Option option in AppOptions.Create(_app, debug))
        {
            root.Options.Add(option);
        }

        // An option's action runs only before its command's own, so the root has one, which does nothing.
        root.SetAction(_ => { });
        _commands = new RuntimeCommands(root, _query, _queryOutput, files, _terminal);

        // The console's own commands and subjects of query, each given only the services it uses.
        _commands.Add(new OpenCommand(_app, files, assets, world).Create(progress));
        _commands.Add(
            new Command("new", "Makes the file of an asset")
            {
                new AssetCommand(_app, files, assets, threads, _terminal).Create(progress),
            }
        );
        _commands.Add(new ScreenshotCommand(_app, events).Create());

        // The path of each screenshot that the renderer saved is a result. It lasts as the events of the run do.
        _ = events.Subscribe<ScreenshotSaved>(saved => _terminal.WriteResult(saved.Path));

        _commands.Add(new Command("save", "Saves what the run holds") { SaveSettingsCommand.Create(settings) });
        _commands.Add(new BakeCommand(_app, assets).Create(progress));
        _commands.Add(new ImportCommand(_app, files, assets, _terminal).Create(progress));
        _commands.Add(new ExportCommand(_app, assets).Create(progress));
        _commands.Add(new SetCommand(_app, settings, assets, world, threads).Create(progress));
        _commands.Add(new ResetCommand(settings).Create());
        _commands.Add(new SpawnCommand(_app, world, assets, _terminal).Create());
        WaitCommand wait = new(world, threads, rendering);
        _commands.Add(wait.Create());
        _commands.AddPump(wait);
        _commands.Add(new GoToCommand(_app, assets, world, threads).Create(progress));
        _commands.Add(new ExitCommand(_app).Create());
        _commands.Add(RestartCommand.Create(_app));
        _commands.Add(FlushCommand.Create(rendering, world));
        _commands.Add(new DomainQuery(_app, files, assets, world).Create());
        _commands.Add(ComponentsQuery.Create());
        _commands.Add(new AssetQuery(_app, assets).Create());
        _commands.Add(settingsQuery.Create());
        _commands.Add(StatsQuery.Create());
        _commands.Add(LogQuery.Create());
        _commands.Add(new WorldQuery(assets, world).Create());

        // The commands of Core and the other gems, as they come.
        services.Get<ConsoleCommands>().Take(_commands.Add);

        // No typed line runs until the world has started.
        _commands.Run(_ => world.Started);
    }

    public void Run(string line) => _sent.Enqueue(line);

    /// <summary>
    /// Runs the next typed line when the current command has ended.
    /// </summary>
    public void Update(in Frame frame)
    {
        _commands.Pump();

        if (_commands.IsRunning)
            return;

        // The owner's messages come on the input, so the console reads no lines from it.
        if (_sent.TryDequeue(out string? line) || (_app.Owner is null && _terminal.Lines.TryRead(out line)))
        {
            Result ran = _commands.Execute(line);
            if (!ran.Ok)
                Log.Error($"Couldn't run '{line}': {ran.Error}");
        }
    }
}
