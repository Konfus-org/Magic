using System.Text.Json.Nodes;
using Magic.Debugging;

namespace Magic.CommandLine.Commands;

/// <summary>
/// <c>query log</c>: prints the path of the log file of this process, and how many warnings and errors were logged.
/// </summary>
internal static class LogQuery
{
    public static JsonObject Describe() =>
        new()
        {
            ["path"] = Log.FilePath,
            ["warnings"] = Log.WarningCount,
            ["errors"] = Log.ErrorCount,
        };

    /// <summary>
    /// <c>query log</c>, which prints what <see cref="Describe"/> gives.
    /// </summary>
    internal static ConsoleQuery Create() =>
        new(
            "log",
            "Prints the path of the log file of this process, and how many warnings and errors were logged",
            _ => Describe()
        );
}
