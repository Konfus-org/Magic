using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Runtime.CompilerServices;
using Magic.Utils;

namespace Magic.Debugging;

/// <summary>
/// Logs from any thread to the terminal and to each registered sink.
/// </summary>
/// <remarks>
/// With <c>onScreen</c>, the debug UI also shows a line on screen, for <c>showForSec</c> seconds, or for the time that
/// its settings give when that is null.
/// </remarks>
public static class Log
{
    /// <summary>
    /// Guards the sinks, so that a sink gets each line one time, in order, and never two at a time.
    /// </summary>
    private static readonly Lock _lock = new();

    private static readonly List<ILogSink> _sinks = [];

    private static int _errorCount;

    private static int _warningCount;

    /// <summary>
    /// The file that holds the log of this process, in <c>Logs/</c> beside Magic; null when the run has none.
    /// </summary>
    public static string? FilePath { get; internal set; }

    /// <summary>
    /// The lowest level that the log writes. A lower line is dropped, but a warning or an error is still counted.
    /// </summary>
    public static Level MinLevel { get; set; } = Level.Info;

    /// <summary>
    /// How many errors were logged, at any level of <see cref="MinLevel"/>.
    /// </summary>
    public static int ErrorCount => Volatile.Read(ref _errorCount);

    /// <summary>
    /// How many warnings were logged, at any level of <see cref="MinLevel"/>.
    /// </summary>
    public static int WarningCount => Volatile.Read(ref _warningCount);

    /// <summary>
    /// Detail that is usually noise: logged only when <see cref="MinLevel"/> is <see cref="Level.Verbose"/>.
    /// </summary>
    public static void Verbose(
        string message,
        [CallerMemberName] string member = "",
        [CallerFilePath] string file = "",
        [CallerLineNumber] int line = 0
    ) => Write(Level.Verbose, message, member, file, line, false, null);

    /// <summary>
    /// What happened, as it goes.
    /// </summary>
    public static void Info(
        string message,
        bool onScreen = false,
        float? showForSec = null,
        [CallerMemberName] string member = "",
        [CallerFilePath] string file = "",
        [CallerLineNumber] int line = 0
    ) => Write(Level.Info, message, member, file, line, onScreen, showForSec);

    /// <summary>
    /// Something works, only worse. Counted as a warning at any <see cref="MinLevel"/>.
    /// </summary>
    public static void Warn(
        string message,
        bool onScreen = false,
        float? showForSec = null,
        [CallerMemberName] string member = "",
        [CallerFilePath] string file = "",
        [CallerLineNumber] int line = 0
    )
    {
        Interlocked.Increment(ref _warningCount);
        Write(Level.Warn, message, member, file, line, onScreen, showForSec);
    }

    /// <summary>
    /// Something failed, and is skipped or replaced, and the frame goes on. Counted as an error at any <see cref="MinLevel"/>.
    /// </summary>
    public static void Error(
        string message,
        bool onScreen = false,
        float? showForSec = null,
        [CallerMemberName] string member = "",
        [CallerFilePath] string file = "",
        [CallerLineNumber] int line = 0
    )
    {
        Interlocked.Increment(ref _errorCount);
        Write(Level.Error, message, member, file, line, onScreen, showForSec);
    }

    /// <summary>
    /// Something failed that the run cannot recover from; the caller decides what happens next. Counted as an error.
    /// </summary>
    public static void Critical(
        string message,
        [CallerMemberName] string member = "",
        [CallerFilePath] string file = "",
        [CallerLineNumber] int line = 0
    )
    {
        Interlocked.Increment(ref _errorCount);
        Write(Level.Critical, message, member, file, line, false, null);
    }

    /// <summary>
    /// Sends each line logged from now on to <paramref name="sink"/>, until the subscription is disposed.
    /// </summary>
    /// <remarks>
    /// Disposal waits until the sink has each line logged before, so the sink can close after it. Do not dispose the
    /// subscription inside the sink's <see cref="ILogSink.Write"/>.
    /// </remarks>
    public static Subscription Register(ILogSink sink)
    {
        lock (_lock)
            _sinks.Add(sink);

        return new Subscription(() =>
        {
            lock (_lock)
                _sinks.Remove(sink);
        });
    }

    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "Whatever a sink throws, it is logged and the sink is dropped; the log goes on."
    )]
    private static void Write(
        Level level,
        string message,
        string member,
        string file,
        int line,
        bool onScreen,
        float? showForSec
    )
    {
        if (level < MinLevel)
            return;

        Entry logged = new(
            DateTime.Now,
            level,
            message,
            Environment.CurrentManagedThreadId,
            file,
            line,
            member,
            onScreen,
            showForSec
        );
        lock (_lock)
        {
            // In reverse, so that a sink that throws can be removed in the loop. It is removed before the error is
            // logged, so that it does not get the line about itself.
            for (int i = _sinks.Count - 1; i >= 0; i--)
            {
                ILogSink sink = _sinks[i];
                try
                {
                    sink.Write(logged);
                }
                catch (Exception ex)
                {
                    _sinks.RemoveAt(i);
                    Error($"The log sink {sink.GetType().FullName} threw and was removed: {ex}");
                }
            }
        }

        Terminal.WriteLog(logged);
    }

    /// <summary>
    /// How much a line matters, from least to most.
    /// </summary>
    public enum Level
    {
        Verbose,
        Info,
        Warn,
        Error,
        Critical,
    }

    /// <summary>
    /// One line of the log, with where it was logged.
    /// </summary>
    public readonly record struct Entry(
        DateTime Timestamp,
        Level Level,
        string Message,
        int ThreadId,
        string CallerFile,
        int CallerFileLineNumber,
        string CallerMemberName,
        bool IsOnScreen,
        float? ShowForSec
    )
    {
        public override string ToString() =>
            $"[{Timestamp:HH:mm:ss.fff}] [{Level}] [thread {ThreadId}] {Message} "
            + $"({Path.GetFileName(CallerFile)}:{CallerFileLineNumber} in {CallerMemberName})";
    }
}
