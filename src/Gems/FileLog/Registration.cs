using System.Diagnostics;
using System.Globalization;
using Magic.Debugging;
using Magic.Files;
using Magic.Gem;

namespace Magic.FileLog;

public static class Registration
{
    public static void Register(GemDescription gem) =>
        gem.Provides(static services =>
                LogFile.Open(services.Get<IFileSystem>(), GetPath(services.Get<Folders>()), services.Get<Log>())
            )
            .Command(static services => services.Get<LogFile>().CreateCommand(services.Get<Log>()));

    // The path of the log file of this process, which stays the same for each run of the process.
    private static string GetPath(Folders folders)
    {
        using Process self = Process.GetCurrentProcess();
        string started = self.StartTime.ToString("yyyy-MM-dd_HH-mm-ss.fff", CultureInfo.InvariantCulture);

        return folders.RelativeToInstall("Logs", $"{started}_{Environment.ProcessId}.log");
    }
}
