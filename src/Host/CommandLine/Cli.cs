using System.CommandLine;
using System.Globalization;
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
using RuntimeCommands = Magic.CommandLine.Services.Commands;

namespace Magic.CommandLine;

/// <summary>
/// The commands of Magic, run against the <see cref="App"/>.
/// </summary>
/// <remarks>
/// The command line that Magic started with is the first command, and each line typed into the terminal runs the same
/// commands.
/// </remarks>
internal sealed class Cli
{
    private readonly RootCommand _cliCommands;

    /// <summary>
    /// <c>query</c>, which takes the subjects that the gems add.
    /// </summary>
    private readonly Command _query;

    /// <summary>
    /// The <c>--out</c> option of <c>query</c>, which a subject that a gem adds reads as Magic's own do.
    /// </summary>
    private readonly Option<string> _queryOutput = QueryCommand.CreateOutput();

    public Cli(
        App app,
        DebugSettings debug,
        Settings settings,
        IFileSystem files,
        EventCoordinator events,
        Threads threads,
        Rendering rendering,
        Assets assets,
        World world
    )
    {
        SettingsQuery settingsQuery = new(settings);
        _query = QueryCommand.Create(app, settings, settingsQuery, files, world, _queryOutput);

        // The root holds the commands that others go under: query reads a path or the subject under it, and new passes
        // the options that it does not know to dotnet new. The options set how the app runs, given before or after
        // the verb.
        _cliCommands = new("Magic CLI.\nAllows interaction with the Magic game engine from the command line.")
        {
            Subcommands = { NewCommand.Create(), _query },
            Options =
            {
                CreateOption<string[]>(
                    "--owner",
                    "Run for an app on this computer, as --owner Wizard 1234, and exit when it stops sending",
                    values => app.Owner = ParseOwner(values)
                ),
                CreateOption<bool>("--headless", "Run without a GUI (headless mode)", value => app.IsHeadless = value),
                CreateOption<Log.Level>(
                    "--verbosity",
                    "The lowest level that the log prints: verbose, info, warn, error or critical",
                    value => debug.Verbosity = value,
                    "-v"
                ),
                CreateOption<bool>(
                    "--fail-on-error",
                    "Exit with code 2 as soon as an error is logged",
                    value => debug.IsErrorFatal = value
                ),
                CreateOption<string>(
                    "--name",
                    "Name the window from the moment it opens, as --name \"my run\"",
                    value => app.Name = value
                ),
                CreateOption<string[]>(
                    "--configure",
                    "Set settings as their gems are made, as --configure Window.Mode=windowed Rendering.Resolution=\"1280 720\"",
                    pairs =>
                    {
                        foreach (string pair in pairs)
                        {
                            string[] keyAndValue = pair.Split('=', 2, StringSplitOptions.TrimEntries);
                            if (keyAndValue.Length == 2)
                                settings.Configure(keyAndValue[0], keyAndValue[1]);
                            else
                                Log.Error($"--configure {pair} was not set: it is no Key=value.");
                        }
                    }
                ),
            },
        };

        // An option's action runs only before its command's own, so the root has one, which does nothing.
        _cliCommands.SetAction(_ => { });
        Commands = new RuntimeCommands(_cliCommands, _query, _queryOutput, files, Terminal.Progress);

        // Magic's own commands and subjects of query, each given only the services it uses. They join the console as
        // the gems' do, before the first line is parsed.
        Commands.Add(new OpenCommand(app, files, assets, world).Create(Terminal.Progress));
        Commands.Add(new AssetCommand(app, files, assets, threads).Create(Terminal.Progress), under: "new");
        Commands.Add(new ScreenshotCommand(app, events).Create());

        // The path of each screenshot that the renderer saved is a result. It lasts as the events of the run do.
        _ = events.Subscribe<ScreenshotSaved>(saved => Terminal.WriteResult(saved.Path));

        Commands.Add(SaveSettingsCommand.Create(settings), under: "save");
        Commands.Add(new BakeCommand(app, assets).Create(Terminal.Progress));
        Commands.Add(new ImportCommand(app, files, assets).Create(Terminal.Progress));
        Commands.Add(new ExportCommand(app, assets).Create(Terminal.Progress));
        Commands.Add(new SetCommand(app, settings, assets, world, threads).Create(Terminal.Progress));
        Commands.Add(new ResetCommand(settings).Create());
        Commands.Add(new SpawnCommand(app, world, assets).Create());
        WaitCommand wait = new(world, threads, rendering);
        Commands.Add(wait.Create());
        Commands.AddPump(wait);
        Commands.Add(new GoToCommand(app, assets, world, threads).Create(Terminal.Progress));
        Commands.Add(new ExitCommand(app).Create());
        Commands.Add(RestartCommand.Create(app));
        Commands.Add(FlushCommand.Create(rendering, world));
        Commands.Add(new DomainQuery(app, files, assets, world).Create());
        Commands.Add(ComponentsQuery.Create());
        Commands.Add(new AssetQuery(app, assets).Create());
        Commands.Add(settingsQuery.Create());
        Commands.Add(StatsQuery.Create());
        Commands.Add(LogQuery.Create());
        Commands.Add(new WorldQuery(assets, world).Create());

        // Every option is recursive, and its action applies its value before the command runs. A list option takes each
        // value after it, up to the next option or command.
        static Option<T> CreateOption<T>(string name, string description, Action<T> apply, params string[] aliases)
        {
            Option<T> option = new(name, aliases)
            {
                Description = description,
                Recursive = true,
                AllowMultipleArgumentsPerToken = true,
            };
            option.Action = new OptionAction(parsed => apply(parsed.GetRequiredValue(option)));

            return option;
        }

        // An owner is a name and a port, as --owner Wizard 5211.
        static AppOwner? ParseOwner(string[] values)
        {
            if (
                values.Length == 2
                && int.TryParse(values[1], CultureInfo.InvariantCulture, out int port)
                && port is > 0 and <= ushort.MaxValue
            )
                return new AppOwner(values[0], port);

            Log.Error(
                $"--owner {string.Join(' ', values)} was not set: give a name and a port, as --owner Wizard 1234."
            );

            return null;
        }
    }

    /// <summary>
    /// The service that registers and runs the commands of the run.
    /// </summary>
    public RuntimeCommands Commands { get; }

    /// <summary>
    /// Runs the next typed line when the current command has ended.
    /// </summary>
    public void Pump()
    {
        Commands.Pump();

        if (Commands.IsRunning)
            return;

        if (Terminal.Typed.TryRead(out string? line))
        {
            Result ran = Commands.Execute(line);
            if (!ran.Ok)
                Log.Error($"Couldn't run '{line}': {ran.Error}");
        }
    }
}
