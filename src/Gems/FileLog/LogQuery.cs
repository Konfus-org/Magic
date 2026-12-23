using System.Text.Json.Nodes;
using Magic.CommandLine;
using Magic.Debugging;

namespace Magic.FileLog;

/// <summary>
/// <c>query log</c>: prints the path of the log file of this process, and how many warnings and errors were logged.
/// </summary>
internal static class LogQuery
{
    internal static ConsoleQuery Create(LogFile log) =>
        new(
            "log",
            "Prints the path of the log file of this process, and how many warnings and errors were logged",
            _ => new JsonObject
            {
                ["path"] = log.Path,
                ["warnings"] = Log.WarningCount,
                ["errors"] = Log.ErrorCount,
            }
        );
}
