using System.Text.Json.Nodes;
using Magic.Debugging;
using Magic.Utils;

namespace Magic.CLI.BuiltIn;

// query log: the log file of this process, and how many warnings and errors the log got.
internal static class LogQuery
{
    public static Command CreateCommand(FileLogger file, Log log) =>
        new(
            "query log",
            "Prints the path of the log file of this process, and how many warnings and errors were logged",
            _ =>
                Result.Success<JsonObject?>(
                    new JsonObject
                    {
                        ["path"] = file.Path,
                        ["warnings"] = log.WarningCount,
                        ["errors"] = log.ErrorCount,
                    }
                )
        );
}
