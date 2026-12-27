using System.Threading.Channels;
using Magic.CommandLine;
using Magic.Utils;

namespace Magic.Testing;

/// <summary>
/// A terminal in memory: a test enters the lines, and reads the results that the commands write.
/// </summary>
public sealed class FakeTerminal : ITerminal, IProgress<LoadProgress>
{
    private readonly Channel<string> _lines = Channel.CreateUnbounded<string>();

    private readonly Channel<string> _ownerMessages = Channel.CreateUnbounded<string>();

    private readonly List<string> _results = [];

    /// <summary>
    /// Each result that a command wrote, in the order that they came.
    /// </summary>
    public IReadOnlyList<string> Results
    {
        get
        {
            lock (_results)
                return [.. _results];
        }
    }

    public ChannelReader<string> Lines => _lines.Reader;

    public ChannelReader<string> OwnerMessages => _ownerMessages.Reader;

    public IProgress<LoadProgress> Progress => this;

    public void WriteResult(string line)
    {
        lock (_results)
            _results.Add(line);
    }

    public void Enter(string line) => _lines.Writer.TryWrite(line);

    public void Report(LoadProgress value) { }
}
