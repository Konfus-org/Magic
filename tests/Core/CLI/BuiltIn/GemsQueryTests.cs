using Magic.Testing;
using Xunit;

namespace Magic.Tests.CLI.BuiltIn;

/// <summary>
/// <c>query gems</c> prints the gems of the run.
/// </summary>
[Collection<ArchWorlds>]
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
