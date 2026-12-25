using System.Text.Json.Nodes;
using Magic.CommandLine;
using Magic.Debugging;
using Magic.Files;
using Magic.Projects;

namespace Magic.FileLog;

/// <summary>
/// The gem that writes the log of the process to a file.
/// </summary>
public static class Registration
{
    public static void Register(GemDescription gem) =>
        gem.Provides(static services => LogFile.Open(services.Get<IFileSystem>()))
            .Command(static services => CreateLogQuery(services.Get<LogFile>()));

    // query log: the log file of this process, and how many warnings and errors were logged.
    private static CliQuery CreateLogQuery(LogFile log) =>
        new(
            "log",
            "Prints the path of the log file of this process, and how many warnings and errors were logged",
            _ => new JsonObject
            {
                ["path"] = log.Path,
                ["warnings"] = ProcessLog.One.WarningCount,
                ["errors"] = ProcessLog.One.ErrorCount,
            }
        );
}
