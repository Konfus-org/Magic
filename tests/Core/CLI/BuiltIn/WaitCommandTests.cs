using Magic.Testing;
using Xunit;

namespace Magic.Tests.CLI.BuiltIn;

/// <summary>
/// <c>wait</c> holds the next line back until a number of frames or seconds passed, or until a world is open.
/// </summary>
public sealed class WaitCommandTests
{
    [Fact]
    public void WaitLetsTheNumberOfFramesPassBeforeTheNextLineRuns()
    {
        using CliRun cli = new();
        uint before = cli.Run.CreateNextFrame().Index;

        cli.Enter("wait 5");

        Assert.True(cli.Run.CreateNextFrame().Index - before > 5);
    }

    [Fact]
    public void WaitWithSecondsLetsThatTimePassBeforeTheNextLineRuns()
    {
        using CliRun cli = new(Scene.Assets, Scene.Register);
        FakeTime time = cli.Run.Time;
        long start = time.GetTimestamp();

        cli.Terminal.Enter("wait 5s");
        cli.Terminal.Enter($"query asset --id {Scene.TreeId}");
        cli.Run.UpdateUntil(() =>
        {
            time.Advance(TimeSpan.FromSeconds(1));

            return cli.Terminal.Results.Count > 0;
        });

        Assert.True(time.GetElapsedTime(start) >= TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void WaitLoadedHoldsTheNextLineWhileNoDomainIsOpen()
    {
        using CliRun cli = new(Scene.Assets, Scene.Register);
        int frames = 0;

        cli.Terminal.Enter("wait loaded");
        cli.Terminal.Enter($"query asset --id {Scene.TreeId}");
        cli.Run.UpdateUntil(() => frames++ == 10);

        Assert.Empty(cli.Terminal.Results);
    }

    [Fact]
    public void WaitLoadedLetsTheNextLineRunWhenADomainIsOpen()
    {
        using CliRun cli = new(Scene.Assets, Scene.Register);
        cli.Enter("open Yard");

        cli.Terminal.Enter("wait loaded");
        cli.Enter($"query asset --id {Scene.TreeId}");

        Assert.Single(cli.Terminal.Results);
    }

    [Theory]
    [InlineData("soon")]
    [InlineData("-5")]
    [InlineData("xs")]
    public void WaitForWhatIsNoTimeFailsWithTheWord(string until)
    {
        using CliRun cli = new();

        cli.Enter($"wait {until}");

        Assert.Contains(until, Assert.Single(cli.Errors), StringComparison.Ordinal);
    }
}
