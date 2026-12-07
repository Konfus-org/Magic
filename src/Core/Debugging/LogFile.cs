using System.Diagnostics.CodeAnalysis;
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
/// The file holds each line at or above <see cref="Log.MinLevel"/>. Each line is on disk as soon as it is logged, so a
/// run that is killed keeps its log. The folder keeps the files of the last runs, and the oldest go as a new one is
/// made.
/// </remarks>
internal sealed class LogFile : Disposable, ILogSink
{
    /// <summary>
    /// The time at the start of a log or crash file's name, which sorts the files by age.
    /// </summary>
    internal const string TimeFormat = "yyyy-MM-dd_HH-mm-ss.fff";

    /// <summary>
    /// How many log files the folder keeps, this run's among them.
    /// </summary>
    private const int KeptFiles = 20;

    private readonly StreamWriter _writer;

    private LogFile(StreamWriter writer) => _writer = Track(writer);

    /// <summary>
    /// The folder of the log and crash files.
    /// </summary>
    [SuppressMessage(
        "ApiDesign",
        "RS0030:Do not use banned APIs",
        Justification = "A crash file can come before any file system exists."
    )]
    internal static string Folder => Path.Join(AppContext.BaseDirectory, "Logs");

    /// <summary>
    /// Starts the log file of this process and gives its path to <see cref="Log.FilePath"/>. The subscription closes
    /// the file. Without a file that can be written, it logs a warning and the run goes on with no log file.
    /// </summary>
    [SuppressMessage(
        "ApiDesign",
        "RS0030:Do not use banned APIs",
        Justification = "The file system has no file that stays open, and a log line must be on disk as it is logged."
    )]
    [SuppressMessage(
        "Reliability",
        "CA2000:Dispose objects before losing scope",
        Justification = "The subscription that it returns disposes the file."
    )]
    public static Subscription Start(IFileSystem files)
    {
        // The process id keeps two runs that start together apart.
        string name = string.Create(
            CultureInfo.InvariantCulture,
            $"{DateTime.Now.ToString(TimeFormat, CultureInfo.InvariantCulture)}_{Environment.ProcessId}.log"
        );
        string path = files.Combine(Folder, name);
        Result made = files.CreateDirectory(Folder);
        if (!made.Ok)
            return StartWithout(path, made.Error);

        // Delete the oldest files, so that the folder keeps KeptFiles with this one. A file that another run still
        // writes cannot be deleted, and stays.
        Result<string[]> logs = files.EnumerateFiles(Folder, "*.log", false);
        foreach (string old in logs.Ok ? logs.Value.OrderDescending().Skip(KeptFiles - 1) : [])
        {
            Result deleted = files.Delete(old);
            if (!deleted.Ok)
                Log.Verbose($"The old log file {old} was not deleted: {deleted.Error}");
        }

        LogFile file;
        try
        {
            // Another process can read the file while this one writes it.
            FileStream stream = new(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            file = new LogFile(new StreamWriter(stream) { AutoFlush = true });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return StartWithout(path, ex.Message);
        }

        Log.FilePath = path;
        Subscription registered = Log.Register(file);

        return new Subscription(() =>
        {
            registered.Dispose();
            file.Dispose();
        });
    }

    public void Write(in Log.Entry line) => _writer.WriteLine(line.ToString());

    private static Subscription StartWithout(string path, string why)
    {
        Log.Warn($"The log file {path} could not be made, so this run has none: {why}");

        return new Subscription(() => { });
    }
}
