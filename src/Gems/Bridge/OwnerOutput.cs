using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using System.Threading.Channels;
using Magic.Debugging;
using Magic.Threading;
using Magic.Utils;

namespace Magic.Bridge;

/// <summary>
/// Writes the messages and the log to the owner, one message on each line, in the order that they came.
/// </summary>
/// <remarks>
/// Any thread gives it messages, and one task writes them, so an owner that reads slowly does not hold up the thread
/// that logs. Its end waits until each message is written, as the next run writes to the same output. A process that
/// exits at once, or that logs a critical line before it crashes, waits a short time for them. A process that is
/// killed loses what is not written yet.
/// </remarks>
internal sealed class OwnerOutput : Disposable
{
    /// <summary>
    /// The lines kept until the owner is ready for them. The oldest go first past the limit.
    /// </summary>
    internal const int EarlyLimit = 1000;

    // How long an exit or a crash waits for an owner that does not read. The owner stops an engine after 3 s.
    private static readonly TimeSpan _exitLimit = TimeSpan.FromSeconds(2);

    private readonly AppOwner _owner;

    private readonly Stream _output;

    private readonly TextWriter _errors;

    private readonly Channel<Outgoing> _outgoing = Channel.CreateUnbounded<Outgoing>(
        new UnboundedChannelOptions { SingleReader = true }
    );

    /// <summary>
    /// Starts the task that writes to <paramref name="output"/>.
    /// </summary>
    /// <remarks>
    /// The first failure to write goes to <paramref name="errors"/>. It cannot go to the log, which would send it here
    /// again.
    /// </remarks>
    internal OwnerOutput(AppOwner owner, Stream output, TextWriter errors, Log log)
    {
        _owner = owner;
        _output = output;
        _errors = errors;
        AppDomain.CurrentDomain.ProcessExit += FlushAtExit;
        WriteAsync().FireAndForget(log);
    }

    /// <summary>
    /// Sends a line of the log, once the owner is ready for it.
    /// </summary>
    public void Write(in Log.Entry line)
    {
        _outgoing.Writer.TryWrite(new Outgoing.Line(line));

        // The process can end right after a critical line with no exit event, as a crash does.
        if (line.Level == Log.Level.Critical)
            Flush(_exitLimit);
    }

    public void Send<T>(T message, JsonTypeInfo<T> jsonType) =>
        _outgoing.Writer.TryWrite(new Outgoing.Message(JsonSerializer.SerializeToUtf8Bytes(message, jsonType)));

    /// <summary>
    /// Makes the owner ready after the messages sent before, and sends it the lines that waited.
    /// </summary>
    public void StartLog() => _outgoing.Writer.TryWrite(new Outgoing.LogStart());

    /// <summary>
    /// Makes the owner stopping after the messages sent before, so that no line follows.
    /// </summary>
    public void EndLog() => _outgoing.Writer.TryWrite(new Outgoing.LogEnd());

    protected override void OnDispose()
    {
        AppDomain.CurrentDomain.ProcessExit -= FlushAtExit;

        // A wait at a boundary: the log is the last part of a run to end, after the game and the render thread. It has
        // no limit, as a second writer would mix its messages with those of this one.
        Flush(Timeout.InfiniteTimeSpan);
        _outgoing.Writer.TryComplete();
    }

    private void FlushAtExit(object? sender, EventArgs e) => Flush(_exitLimit);

    // Waits until what was sent before is written, or until the limit.
    private void Flush(TimeSpan limit)
    {
        using ManualResetEventSlim written = new();
        if (_outgoing.Writer.TryWrite(new Outgoing.Mark(written)))
            written.Wait(limit);
    }

    // The one writer to the output, and the one that changes what the owner takes. It must not log: a thread that
    // waits in Flush can hold the log.
    private async Task WriteAsync()
    {
        Queue<Log.Entry> early = [];
        bool hasFailed = false;
        try
        {
            await foreach (Outgoing next in _outgoing.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                switch (next)
                {
                    case Outgoing.Message message:
                        WriteLine(message.Json);

                        break;
                    case Outgoing.Line line when _owner.IsReady:
                        WriteLog(line.Entry);

                        break;
                    case Outgoing.Line line:
                        if (early.Count == EarlyLimit)
                            early.Dequeue();
                        early.Enqueue(line.Entry);

                        break;
                    case Outgoing.LogStart:
                        _owner.IsReady = true;
                        while (early.TryDequeue(out Log.Entry waiting))
                        {
                            WriteLog(waiting);
                        }

                        break;
                    case Outgoing.LogEnd:
                        _owner.IsStopping = true;

                        break;
                    case Outgoing.Mark mark:
                        mark.Written.Set();

                        break;
                    default:
                        throw new InvalidOperationException($"{next} has no way to the owner.");
                }
            }
        }
        finally
        {
            // After an unexpected failure nothing is written any more, so nothing may wait for it.
            _outgoing.Writer.TryComplete();
            while (_outgoing.Reader.TryRead(out Outgoing? left))
            {
                (left as Outgoing.Mark)?.Written.Set();
            }
        }

        void WriteLog(in Log.Entry line)
        {
            if (_owner.IsStopping)
                return;

            string level = line.Level switch
            {
                Log.Level.Verbose => "debug",
                Log.Level.Info => "info",
                Log.Level.Warn => "warning",
                Log.Level.Error or Log.Level.Critical => "error",
                _ => "info",
            };
            WriteLine(
                JsonSerializer.SerializeToUtf8Bytes(
                    new Notification<LogParams>("log", new LogParams(level, line.Message)),
                    JsonTypes.Default.NotificationLogParams
                )
            );
        }

        void WriteLine(byte[] json)
        {
            try
            {
                _output.Write(json);
                _output.WriteByte((byte)'\n');
                _output.Flush();
            }
            catch (IOException ex)
            {
                // The output failed, and the log cannot say so through this same output. The end of the input ends the
                // run.
                if (!hasFailed)
                    _errors.WriteLine($"The messages to {_owner.Name} were not written: {ex.Message}");

                hasFailed = true;
            }
        }
    }

    // What the writer gets, in the order that it came. The changes of the log are in it too, so that each line is on
    // the right side of them.
    private abstract record Outgoing
    {
        internal sealed record Message(byte[] Json) : Outgoing;

        internal sealed record Line(Log.Entry Entry) : Outgoing;

        internal sealed record LogStart : Outgoing;

        internal sealed record LogEnd : Outgoing;

        internal sealed record Mark(ManualResetEventSlim Written) : Outgoing;
    }
}
