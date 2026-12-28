using Magic.Testing;
using Magic.Utils;
using Xunit;
using ILogSink = Magic.Debugging.ILogSink;
using Log = Magic.Debugging.Log;

namespace Magic.Tests.Debugging;

/// <summary>
/// The log: which sinks get a line, and how it counts the errors and the warnings.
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

    [Fact]
    public void AnErrorAndACriticalLineAreCountedAsErrors()
    {
        using TestRun run = new();
        Log log = run.Get<Log>();
        log.Error("The first error.");

        log.Critical("The second error.");

        Assert.Equal(2, log.ErrorCount);
    }

    [Fact]
    public void AWarningIsCountedAsAWarning()
    {
        using TestRun run = new();
        Log log = run.Get<Log>();

        log.Warn("The warning.");

        Assert.Equal(1, log.WarningCount);
    }

    [Fact]
    public void ASinkGetsNoLineAfterItsSubscriptionEnds()
    {
        using TestRun run = new();
        Log log = run.Get<Log>();
        Lines lines = new();
        log.Register(lines).Dispose();

        log.Info("A line after the end.");

        Assert.Empty(lines.Messages);
    }

    [Fact]
    public void ALineSaysWhereItWasLogged()
    {
        using TestRun run = new();
        Log log = run.Get<Log>();
        CallerSink sink = new();
        using Subscription registered = log.Register(sink);

        log.Info("The line.");

        Assert.Equal(nameof(ALineSaysWhereItWasLogged), sink.Member);
    }

    // Keeps the member that logged the last line.
    private sealed class CallerSink : ILogSink
    {
        public string? Member { get; private set; }

        public void Write(in Log.Entry line) => Member = line.CallerMemberName;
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
