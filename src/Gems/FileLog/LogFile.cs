using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Linq;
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
    // The time at the start of the name of a log file, so that the names sort by age.
    private const string TimeFormat = "yyyy-MM-dd_HH-mm-ss.fff";

    private const int KeptFiles = 20;

    private readonly StreamWriter? _writer;

    private LogFile(StreamWriter? writer, string folder, string path)
    {
        _writer = writer;
        if (writer is null)
            return;

        Track(writer);
        Log.FilePath = path;
        Assert.CrashFolder = folder;
        Track(() =>
        {
            Log.FilePath = null;
            Assert.CrashFolder = null;
        });
    }

    public void Write(in Log.Entry line) => _writer?.WriteLine(line.ToString());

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
    internal static LogFile Open(IFileSystem files)
    {
        string folder = IFileSystem.Combine(AppContext.BaseDirectory, "Logs");

        // The start of the process and its id name the file, so that each run of the process finds it, and two
        // processes that start together stay apart.
        using Process self = Process.GetCurrentProcess();
        string name = string.Create(
            CultureInfo.InvariantCulture,
            $"{self.StartTime.ToString(TimeFormat, CultureInfo.InvariantCulture)}_{Environment.ProcessId}.log"
        );
        string path = IFileSystem.Combine(folder, name);
        Result made = files.CreateDirectory(folder);
        if (!made.Ok)
            return Without(path, made.Error);

        if (!files.FileExists(path))
            DeleteOldest(files, folder);

        try
        {
            // Another process can read the file while this one writes it.
            FileStream stream = new(path, FileMode.Append, FileAccess.Write, FileShare.Read);

            return new LogFile(new StreamWriter(stream) { AutoFlush = true }, folder, path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Without(path, ex.Message);
        }
    }

    // Deletes the oldest files, so that the folder keeps KeptFiles with the new one. A file that another process
    // still writes cannot be deleted, and stays.
    private static void DeleteOldest(IFileSystem files, string folder)
    {
        Result<string[]> logs = files.EnumerateFiles(folder, "*.log", false);
        foreach (string old in logs.Ok ? logs.Value.OrderDescending().Skip(KeptFiles - 1) : [])
        {
            Result deleted = files.Delete(old);
            if (!deleted.Ok)
                Log.Verbose($"The old log file {old} was not deleted: {deleted.Error}");
        }
    }

    private static LogFile Without(string path, string why)
    {
        Log.Warn($"The log file {path} could not be made, so this run has none: {why}");

        return new LogFile(null, string.Empty, path);
    }
}
