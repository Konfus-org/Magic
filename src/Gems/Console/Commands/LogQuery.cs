using System.Text.Json.Nodes;
using Magic.Debugging;
using Magic.Files;

namespace Magic.CommandLine.Commands;

/// <summary>
/// <c>query log</c>: prints the path of the log file of this process, and how many warnings and errors were logged.
/// </summary>
internal static class LogQuery
{
    public static JsonObject Describe(IFileSystem files) =>
        new()
        {
            ["path"] = files.FileExists(Folders.LogFile) ? Folders.LogFile : null,
            ["warnings"] = Log.WarningCount,
            ["errors"] = Log.ErrorCount,
        };

    /// <summary>
    /// <c>query log</c>, which prints what <see cref="Describe"/> gives.
    /// </summary>
    internal static ConsoleQuery Create(IFileSystem files) =>
        new(
            "log",
            "Prints the path of the log file of this process, and how many warnings and errors were logged",
            _ => Describe(files)
        );
}
