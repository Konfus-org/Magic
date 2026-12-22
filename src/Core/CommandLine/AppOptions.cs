using System.CommandLine;
using Magic.Debugging;

namespace Magic.CommandLine;

/// <summary>
/// The options that set how the app runs: on the command line that Magic starts with, and typed in the console, which
/// can leave out the leading <c>--</c>.
/// </summary>
public static class AppOptions
{
    /// <summary>
    /// Makes the options over <paramref name="app"/> and <paramref name="debug"/>. Each is recursive, and its action
    /// applies its value before the command runs.
    /// </summary>
    public static Option[] Create(App app, DebugSettings debug) =>
        [
            Create<bool>("--headless", "Run without a GUI (headless mode)", value => app.IsHeadless = value),
            Create<Log.Level>(
                "--verbosity",
                "The lowest level that the log prints: verbose, info, warn, error or critical",
                value => debug.Verbosity = value,
                "-v"
            ),
            Create<bool>(
                "--fail-on-error",
                "Exit with code 2 as soon as an error is logged",
                value => debug.IsErrorFatal = value
            ),
            Create<string>(
                "--name",
                "Name the window from the moment it opens, as --name \"my run\"",
                value => app.Name = value
            ),
        ];

    /// <summary>
    /// Makes an option whose action applies its value before the command runs. A list option takes each value after
    /// it, up to the next option or command.
    /// </summary>
    public static Option<T> Create<T>(string name, string description, Action<T> apply, params string[] aliases)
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
}
