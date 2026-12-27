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
/// The answers to the messages of the owner. The input and the output are in memory.
/// </summary>
/// <remarks>
/// The messages are there before the link starts, so that it answers each one as it starts. Its end writes the answers.
/// </remarks>
public sealed class LinkTests
{
    [Fact]
    public void InitializeAnswersWithTheVersionOfTheProtocol()
    {
        using TestRun run = CreateRun();
        run.Terminal.EnterOwnerMessage("""{"id":1,"method":"initialize"}""");

        ImmutableArray<JsonElement> answers = RunLink(run);

        Assert.Equal(1, Assert.Single(answers).GetProperty("result").GetProperty("protocolVersion").GetInt32());
    }

    [Fact]
    public void AnAnswerHasTheIdOfItsRequest()
    {
        using TestRun run = CreateRun();
        run.Terminal.EnterOwnerMessage("""{"id":"first","method":"initialize"}""");

        ImmutableArray<JsonElement> answers = RunLink(run);

        Assert.Equal("first", Assert.Single(answers).GetProperty("id").GetString());
    }

    [Theory]
    [InlineData("""["shared","pixels"]""", "frames")]
    [InlineData("""["shared"]""", null)]
    public void InitializeTakesThePipeOfAnOfferWithPixels(string transports, string? expected)
    {
        using TestRun run = CreateRun();
        run.Terminal.EnterOwnerMessage(CreateOffer(transports));

        RunLink(run);

        Assert.Equal(expected, run.Get<App>().Owner?.FramePipe);
    }

    [Theory]
    [InlineData("""["shared","pixels"]""", true)]
    [InlineData("""["shared"]""", false)]
    public void InitializeAnswersWhetherFramesCome(string transports, bool expected)
    {
        using TestRun run = CreateRun();
        run.Terminal.EnterOwnerMessage(CreateOffer(transports));

        ImmutableArray<JsonElement> answers = RunLink(run);

        JsonElement capabilities = Assert.Single(answers).GetProperty("result").GetProperty("capabilities");
        Assert.Equal(expected, capabilities.TryGetProperty("frames", out _));
    }

    [Fact]
    public void InitializedMakesTheOwnerReady()
    {
        using TestRun run = CreateRun();
        run.Terminal.EnterOwnerMessage("""{"method":"initialized"}""");

        RunLink(run);

        Assert.True(run.Get<App>().Owner?.IsReady);
    }

    [Fact]
    public void ConsoleRunEntersItsLine()
    {
        using TestRun run = CreateRun();
        run.Terminal.EnterOwnerMessage("""{"id":1,"method":"console/run","params":{"line":"query gems"}}""");

        RunLink(run);

        Assert.True(run.Terminal.Lines.TryRead(out string? entered));
        Assert.Equal("query gems", entered);
    }

    [Fact]
    public void ConsoleRunWithAnIdIsAnswered()
    {
        using TestRun run = CreateRun();
        run.Terminal.EnterOwnerMessage("""{"id":7,"method":"console/run","params":{"line":"query gems"}}""");

        ImmutableArray<JsonElement> answers = RunLink(run);

        Assert.Equal(7, Assert.Single(answers).GetProperty("id").GetInt32());
    }

    [Theory]
    [InlineData("""{"method":"console/run","params":{"line":"query gems"}}""")]
    [InlineData("""{"method":"unknown"}""")]
    [InlineData("")]
    public void AMessageThatAsksForNoAnswerGetsNone(string message)
    {
        using TestRun run = CreateRun();
        run.Terminal.EnterOwnerMessage(message);

        ImmutableArray<JsonElement> answers = RunLink(run);

        Assert.Empty(answers);
    }

    [Theory]
    [InlineData("""{"id":1,"method":"console/run"}""", -32602)]
    [InlineData("""{"id":1,"method":"console/run","params":{"line":5}}""", -32602)]
    [InlineData("""{"id":1,"method":"unknown"}""", -32601)]
    [InlineData("not JSON", -32700)]
    public void AMessageThatCannotBeAnsweredFailsWithTheCodeOfTheReason(string message, int expected)
    {
        using TestRun run = CreateRun();
        run.Terminal.EnterOwnerMessage(message);

        ImmutableArray<JsonElement> answers = RunLink(run);

        Assert.Equal(expected, Assert.Single(answers).GetProperty("error").GetProperty("code").GetInt32());
    }

    [Fact]
    public void AMessageAfterOneThatIsNotJsonIsStillAnswered()
    {
        using TestRun run = CreateRun();
        run.Terminal.EnterOwnerMessage("not JSON");
        run.Terminal.EnterOwnerMessage("""{"id":2,"method":"initialize"}""");

        ImmutableArray<JsonElement> answers = RunLink(run);

        Assert.True(answers[^1].TryGetProperty("result", out _));
    }

    [Fact]
    public void ShutdownIsAnsweredAndNoLineOfTheLogFollows()
    {
        using TestRun run = CreateRun();
        run.Terminal.EnterOwnerMessage("""{"method":"initialized"}""");
        run.Terminal.EnterOwnerMessage("""{"id":3,"method":"shutdown"}""");

        ImmutableArray<JsonElement> answers = RunLink(run, "after");

        Assert.Equal(3, Assert.Single(answers).GetProperty("id").GetInt32());
    }

    [Fact]
    public void ALineOfTheLogReachesAnOwnerThatIsReady()
    {
        using TestRun run = CreateRun();
        run.Terminal.EnterOwnerMessage("""{"method":"initialized"}""");

        ImmutableArray<JsonElement> answers = RunLink(run, "a line");

        Assert.Equal("a line", Assert.Single(answers).GetProperty("params").GetProperty("message").GetString());
    }

    [Fact]
    public void TheEndOfTheInputExitsMagic()
    {
        using TestRun run = CreateRun();
        run.Terminal.EndOwnerMessages();

        RunLink(run);

        Assert.True(run.Get<App>().Lifetime.IsCancellationRequested);
    }

    [Fact]
    public void TheEndOfTheLinkDoesNotExitMagic()
    {
        using TestRun run = CreateRun();

        RunLink(run);

        Assert.False(run.Get<App>().Lifetime.IsCancellationRequested);
    }

    [Fact]
    public void ExitEndsTheProcessWithNoError()
    {
        using TestRun run = CreateRun();
        run.Terminal.EnterOwnerMessage("""{"method":"exit"}""");

        RunLink(run);

        Assert.Equal(0, run.ExitCode);
    }

    [Fact]
    public void TheLinkOfTheNextRunAnswersTheMessagesThatComeAfterARestart()
    {
        using TestRun run = CreateRun();
        run.Terminal.EnterOwnerMessage("""{"id":1,"method":"initialize"}""");
        RunLink(run);
        run.Terminal.EnterOwnerMessage("""{"id":2,"method":"initialize"}""");

        ImmutableArray<JsonElement> answers = RunLink(run);

        Assert.Equal(2, Assert.Single(answers).GetProperty("id").GetInt32());
    }

    [Fact]
    public void ARunWithNoOwnerLeavesTheOutputClosed()
    {
        using TestRun run = new();
        bool isOpened = false;

        using Link link = Create(
            run,
            () =>
            {
                isOpened = true;

                return Stream.Null;
            }
        );
        link.Write(CreateLine("a line"));

        Assert.False(isOpened);
    }

    private static TestRun CreateRun()
    {
        TestRun run = new();
        run.SetOwner(new AppOwner("Editor"));

        return run;
    }

    private static string CreateOffer(string transports) =>
        """{"id":1,"method":"initialize","params":{"frames":{"pipe":"frames","transports":""" + transports + "}}}";

    // Starts a link, logs the lines, ends the link, and gives each message that it wrote.
    private static ImmutableArray<JsonElement> RunLink(TestRun run, params ReadOnlySpan<string> logged)
    {
        using MemoryStream output = new();
        using (Link link = Create(run, () => output))
        {
            foreach (string line in logged)
            {
                link.Write(CreateLine(line));
            }
        }

        return
        [
            .. Encoding
                .UTF8.GetString(output.ToArray())
                .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(static line => JsonElement.Parse(line)),
        ];
    }

    // The process does not exit, so nothing waits for the limit.
    private static Link Create(TestRun run, Func<Stream> openOutput) =>
        new(
            run.Get<App>(),
            run.Terminal,
            openOutput,
            TextWriter.Null,
            static _ => new Subscription(static () => { }),
            Timeout.InfiniteTimeSpan,
            run.Get<Log>()
        );

    private static Log.Entry CreateLine(string message) =>
        new(DateTime.UnixEpoch, Log.Level.Info, message, 1, "Test.cs", 1, "Test", false, null);
}
