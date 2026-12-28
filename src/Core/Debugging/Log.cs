using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using Magic.Utils;

namespace Magic.Debugging;

/// <summary>
/// Logs from any thread to the terminal and to each registered sink.
/// </summary>
/// <remarks>
/// <para>
/// The host makes one for the process, because its lines and its counts, which give the exit code, outlive a run. A
/// part takes it in its constructor, and a script takes it from the services in its start.
/// </para>
/// <para>
/// With <c>onScreen</c>, the debug UI also shows a line on screen, for <c>showForSec</c> seconds, or for the time that
/// its settings give when that is null.
/// </para>
/// </remarks>
public sealed class Log
{
    // The most lines that the log keeps for the sinks of the next run. The oldest go first.
    private const int KeptLines = 10_000;

    private readonly TimeProvider _time;

    // Guards the sinks, so that a sink gets each line one time, in order, and never two at a time.
    private readonly Lock _lock = new();

    private readonly List<ILogSink> _sinks = [];

    // The lines logged while no run has its gems, for the sinks that the gems of the next run add; null while a run
    // has its gems.
    private Queue<Entry>? _kept = new();

    private int _errorCount;

    private int _warningCount;

    internal Log(TimeProvider time) => _time = time;

    /// <summary>
    /// The lowest level that the log writes.
    /// </summary>
    /// <remarks>
    /// A lower line is dropped, but a warning or an error is still counted.
    /// </remarks>
    public Level MinLevel { get; internal set; } = Level.Info;

    /// <summary>
    /// Whether the process exits with code 2 once an error is logged, as <c>--fail-on-error</c> asks.
    /// </summary>
    public bool IsErrorFatal { get; internal set; }

    /// <summary>
    /// How many errors were logged, at any level of <see cref="MinLevel"/>.
    /// </summary>
    public int ErrorCount => Volatile.Read(ref _errorCount);

    /// <summary>
    /// How many warnings were logged, at any level of <see cref="MinLevel"/>.
    /// </summary>
    public int WarningCount => Volatile.Read(ref _warningCount);

    /// <summary>
    /// Whether an error was logged while <see cref="IsErrorFatal"/> is set, which ends the process.
    /// </summary>
    internal bool HasFatalError => IsErrorFatal && ErrorCount > 0;

    /// <summary>
    /// Detail that is usually noise: logged only when <see cref="MinLevel"/> is <see cref="Level.Verbose"/>.
    /// </summary>
    public void Verbose(
        string message,
        [CallerMemberName] string member = "",
        [CallerFilePath] string file = "",
        [CallerLineNumber] int line = 0
    ) => Write(Level.Verbose, message, member, file, line, false, null);

    /// <summary>
    /// What happened, as it goes.
    /// </summary>
    public void Info(
        string message,
        bool onScreen = false,
        float? showForSec = null,
        [CallerMemberName] string member = "",
        [CallerFilePath] string file = "",
        [CallerLineNumber] int line = 0
    ) => Write(Level.Info, message, member, file, line, onScreen, showForSec);

    /// <summary>
    /// Something works, only worse.
    /// </summary>
    public void Warn(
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
    /// Something failed, and is skipped or replaced, and the frame goes on.
    /// </summary>
    public void Error(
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
    /// Something failed that the run cannot recover from.
    /// </summary>
    /// <remarks>
    /// The caller decides what happens next.
    /// </remarks>
    public void Critical(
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
    /// <para>
    /// The log keeps the lines from the start of the process until the gems of the first run are made, and from the
    /// end of the gems of a run until those of the next run are made. A sink that registers in that time gets the kept
    /// lines first, so the sink of a gem has the lines from before it was made, and gets no line two times after a
    /// restart. The sink of a gem ends after each other part of its run, so it gets what they log as they end.
    /// </para>
    /// <para>
    /// Disposal waits until the sink has each line logged before, so the sink can close after it. Do not dispose the
    /// subscription inside the sink's <see cref="ILogSink.Write"/>.
    /// </para>
    /// </remarks>
    public Subscription Register(ILogSink sink)
    {
        lock (_lock)
        {
            foreach (Entry line in _kept ?? Enumerable.Empty<Entry>())
            {
                if (WriteTo(sink, line) is { } failed)
                {
                    Error($"The log sink {sink.GetType().FullName} threw and was not added: {failed}");

                    return new Subscription(() => { });
                }
            }

            _sinks.Add(sink);
        }

        return new Subscription(() =>
        {
            lock (_lock)
                _sinks.Remove(sink);
        });
    }

    // The gems of a run are made, and their sinks have the kept lines.
    internal void DropKeptLines()
    {
        lock (_lock)
            _kept = null;
    }

    // The gems of a run have ended. In one step, their sinks stop and the sinks of the next run get the lines from
    // now on, so that no line is lost and none goes to both.
    internal void KeepLines(IEnumerable<Subscription> endedSinks)
    {
        lock (_lock)
        {
            _kept ??= new();
            foreach (Subscription sink in endedSinks)
            {
                sink.Dispose();
            }
        }
    }

    // Gives the line to the sink, and returns what it threw. The caller drops a sink that throws before it logs why,
    // so that the sink does not get the line about itself.
    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "Whatever a sink throws, it is logged and the sink is dropped; the log goes on."
    )]
    private static Exception? WriteTo(ILogSink sink, in Entry line)
    {
        try
        {
            sink.Write(line);

            return null;
        }
        catch (Exception ex)
        {
            return ex;
        }
    }

    private void Write(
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
            _time.GetLocalNow().DateTime,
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
            if (_kept is { } kept)
            {
                kept.Enqueue(logged);
                if (kept.Count > KeptLines)
                    _ = kept.Dequeue();
            }

            // In reverse, so that a sink that throws can be removed in the loop. It is removed before the error is
            // logged, so that it does not get the line about itself.
            for (int i = _sinks.Count - 1; i >= 0; i--)
            {
                ILogSink sink = _sinks[i];
                if (WriteTo(sink, logged) is { } failed)
                {
                    _sinks.RemoveAt(i);
                    Error($"The log sink {sink.GetType().FullName} threw and was removed: {failed}");
                }
            }
        }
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
            string.Create(
                CultureInfo.InvariantCulture,
                $"[{Timestamp:HH:mm:ss.fff}] [{Level}] [thread {ThreadId}] {Message} ({Path.GetFileName(CallerFile)}:{CallerFileLineNumber} in {CallerMemberName})"
            );
    }
}
