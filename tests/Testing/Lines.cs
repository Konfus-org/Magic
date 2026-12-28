using System.Collections.Concurrent;
using System.Linq;
using Magic.Debugging;

namespace Magic.Testing;

/// <summary>
/// A log sink that keeps each line. Any thread.
/// </summary>
public sealed class Lines : ILogSink
{
    private readonly ConcurrentQueue<Log.Entry> _entries = [];

    /// <summary>
    /// The message of each line, in the order that they came.
    /// </summary>
    public IReadOnlyList<string> Messages => [.. _entries.Select(static entry => entry.Message)];

    /// <summary>
    /// The message of each error.
    /// </summary>
    public IReadOnlyList<string> Errors => GetMessages(Log.Level.Error);

    /// <summary>
    /// The message of each warning.
    /// </summary>
    public IReadOnlyList<string> Warnings => GetMessages(Log.Level.Warn);

    /// <summary>
    /// Makes the line of the log that says <paramref name="message"/>, for a sink that a test writes to itself.
    /// </summary>
    public static Log.Entry CreateLine(string message, Log.Level level = Log.Level.Info) =>
        new(DateTime.UnixEpoch, level, message, 1, "Test.cs", 1, "Test", false, null);

    public void Write(in Log.Entry line) => _entries.Enqueue(line);

    private IReadOnlyList<string> GetMessages(Log.Level level) =>
        [.. _entries.Where(entry => entry.Level == level).Select(static entry => entry.Message)];
}
