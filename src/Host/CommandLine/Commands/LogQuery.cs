using System.Text.Json.Nodes;
using Magic.Debugging;

namespace Magic.CommandLine.Commands;

/// <summary>
/// <c>query log</c>: prints the path of the log file of this process, and how many warnings and errors were logged.
/// </summary>
internal static class LogQuery
{
    [ConsoleQuery(
        "log",
        "Prints the path of the log file of this process, and how many warnings and errors were logged"
    )]
    public static JsonObject Describe() =>
        new()
        {
            ["path"] = Log.FilePath,
            ["warnings"] = Log.WarningCount,
            ["errors"] = Log.ErrorCount,
        };
}
