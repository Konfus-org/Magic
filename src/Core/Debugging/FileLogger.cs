using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using Magic.Files;
using Magic.Utils;

namespace Magic.Debugging;

/// <summary>
/// Writes the log of this process to a file of its own in <c>Logs/</c> beside Magic, where a crash file also goes.
/// </summary>
/// <remarks>
/// The file holds each line at or above <see cref="Log.MinLevel"/>, from the start of the process: the log keeps the
/// lines from before the logger is made. Each line is on disk as soon as it is logged, so a run that is killed keeps
/// its log. Each run of the process writes on in the same file. The folder keeps the files of the last processes, and
/// the oldest go as a new one is made.
/// </remarks>
public sealed class FileLogger : Disposable, ILogSink
{
    private const int KeptFiles = 20;

    private readonly StreamWriter? _writer;

    // Without a file that it can write, it logs a warning, and the run goes on with no log file.
    internal FileLogger(LogFileSettings settings, IFileSystem files, string path, Log log)
    {
        if (!settings.Enabled)
            return;

        Result<Stream> opened = Open(files, path, log);
        if (!opened.Ok)
        {
            log.Warn($"The log file {path} was not made, so this run has none: {opened.Error}");

            return;
        }

        Path = path;
        _writer = new StreamWriter(opened.Value) { AutoFlush = true, NewLine = "\n" };

        // A writer whose write failed, as on a full disk, still holds that line and throws again as it closes. The
        // end of the run goes on.
        Track(() =>
        {
            try
            {
                _writer.Dispose();
            }
            catch (IOException ex)
            {
                log.Warn($"The log file {path} was closed without its last lines: {ex.Message}");
            }
        });
    }

    /// <summary>
    /// The path of the file, or null when the run has none.
    /// </summary>
    public string? Path { get; }

    // A stack trace in a message has the line ends of the OS, and the file has one kind.
    public void Write(in Log.Entry line) => _writer?.WriteLine(line.ToString().ReplaceLineEndings("\n"));

    // The start of the process and its id name the file. So each run of the process writes on in it, the names sort
    // by age, and two processes that start together stay apart.
    internal static string GetPathOfProcess(Folders folders)
    {
        using Process self = Process.GetCurrentProcess();
        string started = self.StartTime.ToString("yyyy-MM-dd_HH-mm-ss.fff", CultureInfo.InvariantCulture);

        return folders.RelativeToInstall("Logs", $"{started}_{Environment.ProcessId}.log");
    }

    // Opens the file to write on in it. A new file takes the place of the oldest one in the folder.
    private static Result<Stream> Open(IFileSystem files, string path, Log log)
    {
        string folder = IFileSystem.GetParent(path);
        Result made = files.CreateDirectory(folder);
        if (!made.Ok)
            return Result.Failure(made.Error);

        if (!files.FileExists(path))
            DeleteOldest(files, folder, log);

        return files.OpenForAppend(path);
    }

    // Deletes the oldest files, so that the folder keeps KeptFiles with the new one. A file that another process
    // still writes cannot be deleted, and stays.
    private static void DeleteOldest(IFileSystem files, string folder, Log log)
    {
        Result<string[]> logs = files.EnumerateFiles(folder, "*.log", false);
        foreach (string old in logs.Ok ? logs.Value.OrderDescending().Skip(KeptFiles - 1) : [])
        {
            Result deleted = files.Delete(old);
            if (!deleted.Ok)
                log.Verbose($"The old log file {old} was not deleted: {deleted.Error}");
        }
    }
}
