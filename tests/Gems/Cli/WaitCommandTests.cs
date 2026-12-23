using Magic.Testing;
using Xunit;

namespace Magic.Cli.Tests;

/// <summary>
/// <c>wait</c> holds the next line back until a number of frames passed.
/// </summary>
public sealed class WaitCommandTests
{
    [Fact]
    public void WaitLetsTheNumberOfFramesPassBeforeTheNextLineRuns()
    {
        using CliRun cli = new();
        uint before = cli.Run.NextFrame().Index;

        cli.Enter("wait 5");

        Assert.True(cli.Run.NextFrame().Index - before > 5);
    }
}
