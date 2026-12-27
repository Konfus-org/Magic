using Magic.Testing;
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
        Log log = new(new FakeTime());
        using Subscription registered = log.Register(sink);
        log.Info("The first line, which the sink throws on.");

        log.Info("A line after the sink threw.");

        Assert.Equal(1, sink.Count);
    }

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
