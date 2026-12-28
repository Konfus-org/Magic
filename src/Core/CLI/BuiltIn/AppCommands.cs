using System.Text.Json.Nodes;
using Magic.Debugging;
using Magic.Files;
using Magic.Media;
using Magic.Projects;
using Magic.Utils;
using Magic.Worlds;

namespace Magic.CLI.BuiltIn;

/// <summary>
/// The commands that change the app: <c>open</c>, and the options that say how the process runs.
/// </summary>
/// <remarks>
/// They last for the process, so the command line that Magic starts with runs them before the first run, and a
/// line of the CLI runs them during a run.
/// </remarks>
internal static class AppCommands
{
    public static Command[] Create(App app)
    {
        Parameter<string> project = new(
            "project",
            "The .magic file to run; or the path, the id or the name of a domain of the running project"
        );

        return
        [
            // A command with no name is the line with no command: its options apply, and nothing else runs.
            new Command(string.Empty, "Magic's CLI.", static _ => Command.Done) { Parameters = CreateOptions(app) },
            new Command(
                "open",
                "Opens the project at the given path and runs it, ending the run of any other; or opens a domain of the running project in place of the world",
                (arguments, cancel) => OpenAsync(app, arguments.Get(project), cancel)
            )
            {
                Parameters = [project],
            },
        ];
    }

    // Each option applies before the command of its line runs.
    private static System.Collections.Immutable.ImmutableArray<Parameter> CreateOptions(App app) =>
        [
            new Parameter<bool>("--headless", "Run without a GUI (headless mode)", false)
            {
                IsShared = true,
                Apply = value => app.IsHeadless = value,
            },
            new Parameter<Log.Level>(
                "--verbosity",
                "The lowest level that the log prints: verbose, info, warn, error or critical",
                app.Log.MinLevel
            )
            {
                IsShared = true,
                Aliases = ["-v"],
                Apply = value => app.Log.MinLevel = value,
            },
            new Parameter<bool>("--fail-on-error", "Exit with code 2 as soon as an error is logged", false)
            {
                IsShared = true,
                Apply = value => app.Log.IsErrorFatal = value,
            },
            new Parameter<string?>("--name", "Name the window from the moment it opens, as --name \"my run\"", null)
            {
                IsShared = true,
                Apply = value => app.Name = value ?? string.Empty,
            },
            new Parameter<string?>(
                "--owner",
                "Run for an app that holds the standard input and output, as --owner Wizard",
                null
            )
            {
                IsShared = true,
                Apply = value => app.Owner = value is null ? null : new AppOwner(value),
            },
            new Parameter<string[]>(
                "--configure",
                "Set settings as their gems are made, as --configure Window.Mode=windowed Rendering.Resolution=\"1280 720\"",
                []
            )
            {
                IsShared = true,
                Apply = pairs => Configure(app, pairs),
            },
        ];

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

    // The task ends when a domain is open, which wait loaded waits for. A project that does not read is an error, and
    // whatever runs goes on.
    private static async Task<Result<JsonObject?>> OpenAsync(App app, string path, CancellationToken cancel)
    {
        if (app.Services.Find<World>() is { } world)
        {
            Result<AssetHandle<Domain>> domain = CommandLookups.FindAsset<Domain>(app.Services.Get<Assets>(), path);
            if (domain.Ok)
            {
                Result opened = await world
                    .OpenAsync(domain.Value, app.Terminal.Progress, cancel)
                    .ConfigureAwait(false);

                return opened.Ok ? Command.Done : Result.Failure($"{path} did not open: {opened.Error}");
            }

            if (path.EndsWith(".domain", StringComparison.OrdinalIgnoreCase))
                return Result.Failure($"{path} did not open: {domain.Error}");
        }

        Result<Project> read = Project.Read(app.Services.Get<IFileSystem>(), JsonDialect.CreateCore(), path);
        if (!read.Ok)
            return Result.Failure($"The project {path} did not open: {read.Error}");

        app.Project = read.Value;

        return Command.Done;
    }
}
