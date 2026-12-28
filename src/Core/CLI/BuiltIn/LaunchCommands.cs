using Magic.Debugging;
using Magic.Files;
using Magic.Projects;
using Magic.Utils;

namespace Magic.CLI.BuiltIn;

/// <summary>
/// The commands of the command line that Magic starts with: <c>open</c> and a project, and the options that say how
/// the process runs.
/// </summary>
/// <remarks>
/// Magic runs it one time, before the first run, so a restart keeps what it set. The CLI of a run takes the lines
/// that come after it.
/// </remarks>
internal static class LaunchCommands
{
    public static Command[] Create(App app)
    {
        Parameter<string> project = new("project", "The .magic file to run");
        Parameter<bool> headless = new("--headless", "Run without a GUI (headless mode)", false) { IsShared = true };
        Parameter<Log.Level> verbosity = new(
            "--verbosity",
            "The lowest level that the log prints: verbose, info, warn, error or critical",
            app.Log.MinLevel
        )
        {
            IsShared = true,
            Aliases = ["-v"],
        };
        Parameter<bool> failOnError = new("--fail-on-error", "Exit with code 2 as soon as an error is logged", false)
        {
            IsShared = true,
        };
        Parameter<string?> name = new("--name", "Name the window from the moment it opens, as --name \"my run\"", null)
        {
            IsShared = true,
        };
        Parameter<string?> owner = new(
            "--owner",
            "Run for an app that holds the standard input and output, as --owner Wizard",
            null
        )
        {
            IsShared = true,
        };
        Parameter<string[]> configure = new(
            "--configure",
            "Set settings as their gems are made, as --configure Window.Mode=windowed Rendering.Resolution=\"1280 720\"",
            []
        )
        {
            IsShared = true,
        };

        return
        [
            new Command(
                string.Empty,
                "Magic's command line.\nOpens a project of the Magic game engine.",
                static _ =>
                    Result.Failure(
                        "it has no command; open a project with 'Magic open <project>', or see 'Magic --help'."
                    )
            )
            {
                Parameters = [headless, verbosity, failOnError, name, owner, configure],
            },
            new Command(
                "open",
                "Opens the project at the given path and runs it",
                arguments =>
                {
                    app.IsHeadless = arguments.Get(headless);
                    app.Log.MinLevel = arguments.Get(verbosity);
                    app.Log.IsErrorFatal = arguments.Get(failOnError);
                    app.Name = arguments.Get(name) ?? string.Empty;
                    if (arguments.Get(owner) is { } ownerName)
                        app.Owner = new AppOwner(ownerName);

                    Configure(app, arguments.Get(configure));
                    Open(app, arguments.Get(project));

                    return Command.Done;
                }
            )
            {
                Parameters = [project],
            },
        ];
    }

    private static void Configure(App app, string[] pairs)
    {
        foreach (string pair in pairs)
        {
            string[] keyAndValue = pair.Split('=', 2, StringSplitOptions.TrimEntries);
            if (keyAndValue.Length == 2)
                app.Settings.Configure(keyAndValue[0], keyAndValue[1]);
            else
                app.Log.Error($"--configure {pair} was not set: it is no Key=value.");
        }
    }

    private static void Open(App app, string path)
    {
        Result<Project> read = Project.Read(app.Services.Get<IFileSystem>(), JsonDialect.CreateCore(), path);
        if (read.Ok)
            app.Project = read.Value;
        else
            app.Log.Error($"The project {path} did not open: {read.Error}");
    }
}
