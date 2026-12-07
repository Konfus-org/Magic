using Magic.Utils;
using Xunit;
using ILogSink = Magic.Debugging.ILogSink;
using Log = Magic.Debugging.Log;

namespace Magic.Tests.Debugging;

/// <summary>
/// A sink that throws is taken out of the log, and the log goes on.
/// </summary>
public sealed class LogTests
{
    [Fact]
    public void ASinkThatThrowsGetsNoMoreLines()
    {
        ThrowingSink sink = new();
        using Subscription registered = Log.Register(sink);
        Log.Info("The first line, which the sink throws on.");

        Log.Info("A line after the sink threw.");

        Assert.Equal(1, sink.Count);
    }

    /// <summary>
    /// Counts the lines it gets, and throws on each.
    /// </summary>
    private sealed class ThrowingSink : ILogSink
    {
        public int Count { get; private set; }

        public void Write(in Log.Entry line)
        {
            Count++;

            throw new InvalidOperationException("The sink fails.");
        }
    }
}
