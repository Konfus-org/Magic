using Magic.Testing;
using Xunit;

namespace Magic.Tests.CLI.BuiltIn;

/// <summary>
/// <c>query gems</c> prints the gems of the run.
/// </summary>
public sealed class GemsQueryTests
{
    [Fact]
    public void QueryGemsPrintsEachGemThatTheRunStarted()
    {
        // The gems of a test are named for their places in the run.
        using CliRun cli = new(static _ => { });

        cli.Enter("query gems");

        Assert.Contains("Gem2", cli.GetColumn("gems", "name"));
    }
}
