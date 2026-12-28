using System.CommandLine;
using System.CommandLine.Invocation;
using System.Linq;
using Magic.Debugging;
using Magic.Files;
using Magic.Projects;
using Magic.Setting;
using Magic.Utils;
using ParsedCommand = System.CommandLine.Command;

namespace Magic.CLI;

/// <summary>
/// What the command line that Magic starts with sets for the process: <c>open</c> and a project, or <c>new</c> and a
/// template, and the options that say how the process runs.
/// </summary>
/// <remarks>
/// Magic reads it one time, before the first run, so a restart keeps it. The CLI runs the lines that come after
/// it. Only <c>open</c> runs a project: each other command does its job, and then Magic exits.
/// </remarks>
internal static class LaunchOptions
{
    /// <summary>
    /// Applies <paramref name="commandLine"/> to <paramref name="app"/>. When it does not apply, logs why and
    /// returns false.
    /// </summary>
    public static bool Read(string[] commandLine, App app)
    {
        app.Log.Verbose($"Command line args: {string.Join(", ", commandLine)}");
        Result read = Read(
            commandLine,
            app,
            app.Settings,
            app.Files,
            JsonDialect.CreateCore(),
            NewCommand.RunProcess,
            app.Log
        );
        if (!read.Ok)
            app.Log.Critical($"The command line was not run: {read.Error}");

        return read.Ok;
    }

    /// <summary>
    /// Applies <paramref name="commandLine"/> to the process, or returns why it does not apply.
    /// </summary>
    /// <remarks>
    /// <c>new</c> starts its program with <paramref name="runProcess"/>, as
    /// <see cref="NewCommand.CreateCommand"/> describes.
    /// </remarks>
    public static Result Read(
        string[] commandLine,
        App app,
        Settings settings,
        IFileSystem files,
        JsonDialect json,
        Func<string, IReadOnlyList<string>, Result<int>> runProcess,
        Log log
    )
    {
        Argument<string> path = new("project") { Description = "The .magic file to run" };
        ParsedCommand open = new("open", "Opens the project at the given path and runs it") { path };
        open.SetAction(parsed => OpenProject(app, files, json, parsed.GetRequiredValue(path), log));

        RootCommand root = new(
            "Magic's command line.\nOpens a project of the Magic game engine, or makes a new project or gem."
        )
        {
            Subcommands = { open, NewCommand.CreateCommand(runProcess, log) },
            Options =
            {
                Create<bool>("--headless", "Run without a GUI (headless mode)", value => app.IsHeadless = value),
                Create<Log.Level>(
                    "--verbosity",
                    "The lowest level that the log prints: verbose, info, warn, error or critical",
                    value => log.MinLevel = value,
                    "-v"
                ),
                Create<bool>(
                    "--fail-on-error",
                    "Exit with code 2 as soon as an error is logged",
                    value => log.IsErrorFatal = value
                ),
                Create<string>(
                    "--name",
                    "Name the window from the moment it opens, as --name \"my run\"",
                    value => app.Name = value
                ),
                Create<string>(
                    "--owner",
                    "Run for an app that holds the standard input and output, as --owner Wizard",
                    name => app.Owner = new AppOwner(name)
                ),
                Create<string[]>(
                    "--configure",
                    "Set settings as their gems are made, as --configure Window.Mode=windowed Rendering.Resolution=\"1280 720\"",
                    pairs => Configure(settings, pairs, log)
                ),
            },
        };

        // An option's action runs only before its command's own, so the root has one, which does nothing.
        root.SetAction(_ => { });
        ParseResult parsed = root.Parse(commandLine);
        if (parsed.Errors.Count > 0)
            return Result.Failure(string.Join("; ", parsed.Errors.Select(error => error.Message)));

        if (parsed.Action == root.Action)
        {
            return Result.Failure(
                "it has no command; open a project with 'Magic open <project>', or see 'Magic --help'."
            );
        }

        _ = parsed.Invoke();

        return Result.Success();
    }

    // An option of every command, whose action applies its value before the command runs. A list option takes each
    // value after it, up to the next option or command.
    private static Option<T> Create<T>(string name, string description, Action<T> apply, params string[] aliases)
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

    private static void OpenProject(App app, IFileSystem files, JsonDialect json, string path, Log log)
    {
        Result<Project> read = Project.Read(files, json, path);
        if (read.Ok)
            app.Project = read.Value;
        else
            log.Error($"The project {path} did not open: {read.Error}");
    }

    private static void Configure(Settings settings, string[] pairs, Log log)
    {
        foreach (string pair in pairs)
        {
            string[] keyAndValue = pair.Split('=', 2, StringSplitOptions.TrimEntries);
            if (keyAndValue.Length == 2)
                settings.Configure(keyAndValue[0], keyAndValue[1]);
            else
                log.Error($"--configure {pair} was not set: it is no Key=value.");
        }
    }

    // It does not end the command, so the action of the command still runs after it.
    private sealed class OptionAction(Action<ParseResult> run) : SynchronousCommandLineAction
    {
        public override bool Terminating => false;

        public override int Invoke(ParseResult parseResult)
        {
            run(parseResult);

            return 0;
        }
    }
}
