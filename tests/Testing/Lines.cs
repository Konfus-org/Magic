using Magic.Debugging;

namespace Magic.Testing;

/// <summary>
/// A log sink that keeps the message of each line.
/// </summary>
public sealed class Lines : ILogSink
{
    private readonly List<string> _messages = [];

    public IReadOnlyList<string> Messages => _messages;

    public void Write(in Log.Entry line) => _messages.Add(line.Message);
}
