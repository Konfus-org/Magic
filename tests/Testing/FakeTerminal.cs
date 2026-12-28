using System.Collections.Concurrent;
using System.Threading.Channels;
using Magic.CLI;
using Magic.Utils;

namespace Magic.Testing;

/// <summary>
/// A terminal in memory: a test enters the lines, and reads the results that the commands write.
/// </summary>
public sealed class FakeTerminal : ITerminal, IProgress<LoadProgress>
{
    private readonly Channel<string> _lines = Channel.CreateUnbounded<string>();

    private readonly Channel<string> _ownerMessages = Channel.CreateUnbounded<string>();

    private readonly ConcurrentQueue<string> _results = [];

    /// <summary>
    /// Each result that a command wrote, in the order that they came.
    /// </summary>
    public IReadOnlyList<string> Results => [.. _results];

    public ChannelReader<string> Lines => _lines.Reader;

    public ChannelReader<string> OwnerMessages => _ownerMessages.Reader;

    public IProgress<LoadProgress> Progress => this;

    public void WriteResult(string line) => _results.Enqueue(line);

    public void Enter(string line) => _lines.Writer.TryWrite(line);

    /// <summary>
    /// Gives <paramref name="line"/> as a message of the owner.
    /// </summary>
    public void EnterOwnerMessage(string line) => _ownerMessages.Writer.TryWrite(line);

    /// <summary>
    /// Ends the input, as when the owner stops.
    /// </summary>
    public void EndOwnerMessages() => _ownerMessages.Writer.TryComplete();

    public void Report(LoadProgress value) { }
}
