using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Magic.CLI;
using Magic.Debugging;
using Magic.Files;
using Magic.Utils;

namespace Magic.FileLog;

/// <summary>
/// Writes the log of this process to a file of its own in <c>Logs/</c> beside Magic, where a crash file also goes.
/// </summary>
/// <remarks>
/// The file holds each line at or above <see cref="Log.MinLevel"/>, from the start of the process: the log keeps the
/// lines from before the gem is made. Each line is on disk as soon as it is logged, so a run that is killed keeps its
/// log. Each run of the process writes on in the same file. The folder keeps the files of the last processes, and the
/// oldest go as a new one is made.
/// </remarks>
public sealed class LogFile : Disposable, ILogSink
{
    private const int KeptFiles = 20;

    private readonly StreamWriter? _writer;

    private LogFile(string? path, StreamWriter? writer)
    {
        Path = path;
        _writer = writer;
        if (writer is not null)
            Track(writer);
    }

    /// <summary>
    /// The path of the file, or null when it was not made.
    /// </summary>
    /// <remarks>
    /// The start of the process and its id name the file, so that each run of the process writes on in it, the names
    /// sort by age, and two processes that start together stay apart.
    /// </remarks>
    public string? Path { get; }

    // A stack trace in a message has the line ends of the OS, and the file has one kind.
    public void Write(in Log.Entry line) => _writer?.WriteLine(line.ToString().ReplaceLineEndings("\n"));

    // Without a file that it can write, it logs a warning, and the run goes on with no log file.
    [SuppressMessage(
        "ApiDesign",
        "RS0030:Do not use banned APIs",
        Justification = "The file system has no file that stays open, and a log line must be on disk as it is logged."
    )]
    [SuppressMessage(
        "Reliability",
        "CA2000:Dispose objects before losing scope",
        Justification = "The log file that it returns disposes the writer."
    )]
    internal static LogFile Open(IFileSystem files, Folders folders, Log log)
    {
        string folder = folders.RelativeToInstall("Logs");
        using Process self = Process.GetCurrentProcess();
        string started = self.StartTime.ToString("yyyy-MM-dd_HH-mm-ss.fff", CultureInfo.InvariantCulture);
        string path = IFileSystem.Combine(folder, $"{started}_{Environment.ProcessId}.log");
        Result made = files.CreateDirectory(folder);
        if (!made.Ok)
            return CreateWithoutFile(path, made.Error, log);

        if (!files.FileExists(path))
            DeleteOldest(files, folder, log);

        try
        {
            // Another process can read the file while this one writes it.
            FileStream stream = new(path, FileMode.Append, FileAccess.Write, FileShare.Read);

            return new LogFile(path, new StreamWriter(stream) { AutoFlush = true, NewLine = "\n" });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return CreateWithoutFile(path, ex.Message, log);
        }
    }

    /// <summary>
    /// <c>query log</c>: the file, and how many warnings and errors <paramref name="log"/> got.
    /// </summary>
    internal Command CreateCommand(Log log) =>
        new(
            "query log",
            "Prints the path of the log file of this process, and how many warnings and errors were logged",
            _ =>
                Result.Success<JsonObject?>(
                    new JsonObject
                    {
                        ["path"] = Path,
                        ["warnings"] = log.WarningCount,
                        ["errors"] = log.ErrorCount,
                    }
                )
        );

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

    private static LogFile CreateWithoutFile(string path, string why, Log log)
    {
        log.Warn($"The log file {path} was not made, so this run has none: {why}");

        return new LogFile(null, null);
    }
}
