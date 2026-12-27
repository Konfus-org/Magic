using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Magic.Testing;
using Magic.Utils;
using Xunit;
using Log = Magic.Debugging.Log;

namespace Magic.Bridge.Tests;

/// <summary>
/// The messages that reach the owner, and their order. The output is a stream in memory.
/// </summary>
public sealed class OwnerOutputTests
{
    [Fact]
    public void TheLinesReachAReadyOwnerInTheOrderTheyCame()
    {
        using TestRun run = new();
        using MemoryStream stream = new();
        using (
            OwnerOutput output = Create(
                new AppOwner("Editor") { IsReady = true },
                stream,
                TextWriter.Null,
                run.Get<Log>()
            )
        )
        {
            output.Write(CreateLine("first"));
            output.Write(CreateLine("second"));
        }

        Assert.Equal(["first", "second"], ReadMessages(stream));
    }

    [Fact]
    public void TheLinesFromBeforeTheOwnerIsReadyReachItBeforeTheLinesAfter()
    {
        using TestRun run = new();
        using MemoryStream stream = new();
        using (OwnerOutput output = Create(new AppOwner("Editor"), stream, TextWriter.Null, run.Get<Log>()))
        {
            output.Write(CreateLine("early"));
            SendAnswer(output);
            output.StartLog();
            output.Write(CreateLine("late"));
        }

        Assert.Equal(["answer", "early", "late"], ReadMessages(stream));
    }

    [Fact]
    public void OnlyTheNewestThousandLinesWaitForTheOwner()
    {
        using TestRun run = new();
        using MemoryStream stream = new();
        using OwnerOutput output = Create(new AppOwner("Editor"), stream, TextWriter.Null, run.Get<Log>());
        WriteLines(output, 1002);

        output.StartLog();
        output.Dispose();

        Assert.Equal(Enumerable.Range(2, 1000).Select(static line => $"line {line}"), ReadMessages(stream));
    }

    [Theory]
    [InlineData(Log.Level.Verbose, "debug")]
    [InlineData(Log.Level.Info, "info")]
    [InlineData(Log.Level.Warn, "warning")]
    [InlineData(Log.Level.Error, "error")]
    [InlineData(Log.Level.Critical, "error")]
    public void ALineGoesOutWithTheNameThatTheProtocolGivesItsLevel(Log.Level level, string expected)
    {
        using TestRun run = new();
        using MemoryStream stream = new();
        using OwnerOutput output = Create(
            new AppOwner("Editor") { IsReady = true },
            stream,
            TextWriter.Null,
            run.Get<Log>()
        );

        output.Write(CreateLine("line", level));
        output.Dispose();

        JsonElement message = JsonElement.Parse(stream.ToArray());
        Assert.Equal(expected, message.GetProperty("params").GetProperty("level").GetString());
    }

    [Fact]
    public void NoLineFollowsTheAnswerToAShutdown()
    {
        using TestRun run = new();
        using MemoryStream stream = new();
        using (
            OwnerOutput output = Create(
                new AppOwner("Editor") { IsReady = true },
                stream,
                TextWriter.Null,
                run.Get<Log>()
            )
        )
        {
            output.Write(CreateLine("before"));
            output.EndLog();
            SendAnswer(output);
            output.Write(CreateLine("after"));
        }

        Assert.Equal(["before", "answer"], ReadMessages(stream));
    }

    [Fact]
    public void ACriticalLineHasReachedTheOwnerWhenItsWriteReturns()
    {
        using TestRun run = new();
        using MemoryStream stream = new();
        using OwnerOutput output = Create(
            new AppOwner("Editor") { IsReady = true },
            stream,
            TextWriter.Null,
            run.Get<Log>()
        );
        output.Write(CreateLine("before"));

        output.Write(CreateLine("crash", Log.Level.Critical));

        Assert.Equal(["before", "crash"], ReadMessages(stream));
    }

    [Fact]
    public void AnOutputThatFailsIsReportedOneTime()
    {
        using TestRun run = new();
        using StringWriter errors = new();
        using (
            OwnerOutput output = Create(
                new AppOwner("Editor") { IsReady = true },
                new Failing(),
                errors,
                run.Get<Log>()
            )
        )
        {
            output.Write(CreateLine("first"));
            output.Write(CreateLine("second"));
        }

        Assert.Single(errors.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries));
    }

    [Fact]
    public void AnExitOfTheProcessWaitsUntilTheLinesAreWritten()
    {
        using TestRun run = new();
        using MemoryStream stream = new();
        Action exit = static () => { };
        using OwnerOutput output = new(
            new AppOwner("Editor") { IsReady = true },
            stream,
            TextWriter.Null,
            flush =>
            {
                exit = flush;

                return new Subscription(static () => { });
            },
            Timeout.InfiniteTimeSpan,
            run.Get<Log>()
        );
        output.Write(CreateLine("last"));

        exit();

        Assert.Equal(["last"], ReadMessages(stream));
    }

    [Fact]
    public void AnExitOfTheProcessDoesNotWaitPastTheLimitForAnOwnerThatDoesNotRead()
    {
        using TestRun run = new();
        using Blocking stream = new();
        Action exit = static () => { };
        using OwnerOutput output = new(
            new AppOwner("Editor") { IsReady = true },
            stream,
            TextWriter.Null,
            flush =>
            {
                exit = flush;

                return new Subscription(static () => { });
            },
            TimeSpan.Zero,
            run.Get<Log>()
        );
        output.Write(CreateLine("last"));

        exit();

        bool isWritten = stream.Length > 0;
        stream.Release();
        Assert.False(isWritten);
    }

    [Fact]
    public void AnOutputThatEndedNoLongerWaitsForTheExitOfTheProcess()
    {
        using TestRun run = new();
        bool isRegistered = false;
        OwnerOutput output = new(
            new AppOwner("Editor"),
            Stream.Null,
            TextWriter.Null,
            _ =>
            {
                isRegistered = true;

                return new Subscription(() => isRegistered = false);
            },
            Timeout.InfiniteTimeSpan,
            run.Get<Log>()
        );

        output.Dispose();

        Assert.False(isRegistered);
    }

    // The process does not exit. A critical line waits with no limit, so no test depends on how fast a machine writes.
    private static OwnerOutput Create(AppOwner owner, Stream output, TextWriter errors, Log log) =>
        new(owner, output, errors, static _ => new Subscription(static () => { }), Timeout.InfiniteTimeSpan, log);

    private static Log.Entry CreateLine(string message, Log.Level level = Log.Level.Info) =>
        new(DateTime.UnixEpoch, level, message, 1, "Test.cs", 1, "Test", false, null);

    private static void WriteLines(OwnerOutput output, int count)
    {
        for (int i = 0; i < count; i++)
        {
            output.Write(CreateLine($"line {i}"));
        }
    }

    private static void SendAnswer(OwnerOutput output) =>
        output.Send(new Reply<Done>(null, new Done()), JsonTypes.Default.ReplyDone);

    // The text of each log line and "answer" for each reply, in the order that they were written.
    private static ImmutableArray<string> ReadMessages(MemoryStream stream) =>
        [
            .. Encoding
                .UTF8.GetString(stream.ToArray())
                .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(static line =>
                    JsonElement.Parse(line).TryGetProperty("params", out JsonElement log)
                        ? log.GetProperty("message").GetString() ?? string.Empty
                        : "answer"
                ),
        ];

    // The output of an owner that closed it.
    private sealed class Failing : MemoryStream
    {
        public override void Write(ReadOnlySpan<byte> buffer) => throw new IOException("The pipe is closed.");
    }

    // The output of an owner that does not read: a write waits for Release. It gives up after a time that only a
    // failure reaches, so that the test then fails and does not hang.
    private sealed class Blocking : MemoryStream
    {
        private readonly ManualResetEventSlim _released = new();

        public void Release() => _released.Set();

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            _released.Wait(TimeSpan.FromSeconds(10));
            base.Write(buffer);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                _released.Dispose();

            base.Dispose(disposing);
        }
    }
}
