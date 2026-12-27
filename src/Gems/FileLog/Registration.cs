using System.Text.Json.Nodes;
using Magic.CLI;
using Magic.Debugging;
using Magic.Files;
using Magic.Gem;
using Magic.Utils;

namespace Magic.FileLog;

/// <summary>
/// The gem that writes the log of the process to a file.
/// </summary>
public static class Registration
{
    public static void Register(GemDescription gem) =>
        gem.Provides(static services => LogFile.Open(services.Get<IFileSystem>(), services.Get<Log>()))
            .Command(static services => CreateLogQuery(services.Get<LogFile>(), services.Get<Log>()));

    // query log: the log file of this process, and how many warnings and errors were logged.
    private static Command CreateLogQuery(LogFile file, Log log) =>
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
