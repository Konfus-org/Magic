using Magic.Debugging;
using Magic.Setting;

namespace Magic.CLI.BuiltIn;

/// <summary>
/// The line with no command: the options that say how the process runs, such as <c>--headless</c>.
/// </summary>
/// <remarks>
/// Each option is also an option of each other command, and applies before the command of its line runs.
/// </remarks>
internal static class OptionsCommand
{
    public static Command CreateCommand(App app)
    {
        Log log = app.Services.Get<Log>();
        Settings settings = app.Services.Get<Settings>();

        return new Command(string.Empty, "Magic's CLI.", static _ => Command.Done)
        {
            Parameters =
            [
                new Parameter<bool>("--headless", "Run without a GUI (headless mode)", false)
                {
                    IsShared = true,
                    Apply = value => app.IsHeadless = value,
                },
                new Parameter<Log.Level>(
                    "--verbosity",
                    "The lowest level that the log prints: verbose, info, warn, error or critical",
                    log.MinLevel
                )
                {
                    IsShared = true,
                    Aliases = ["-v"],
                    Apply = value => log.MinLevel = value,
                },
                new Parameter<bool>("--fail-on-error", "Exit with code 2 as soon as an error is logged", false)
                {
                    IsShared = true,
                    Apply = value => log.IsErrorFatal = value,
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
                    Apply = pairs => Configure(settings, log, pairs),
                },
            ],
        };
    }

    private static void Configure(Settings settings, Log log, string[] pairs)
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
}
