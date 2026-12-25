using Magic.Testing;
using Xunit;

namespace Magic.Cli.Tests;

/// <summary>
/// <c>query gems</c>, which Core adds, prints each gem that the run started.
/// </summary>
public sealed class GemsQueryTests
{
    [Fact]
    public void QueryGemsPrintsEachGemThatTheRunStarted()
    {
        using CliRun cli = new();

        cli.Enter("query gems");

        Assert.NotEmpty(cli.LastResult?["gems"]?.AsArray() ?? []);
    }
}
