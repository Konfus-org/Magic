using Magic.Testing;
using Xunit;

namespace Magic.Tests.Debugging;

/// <summary>
/// <c>query stats</c> prints what the meters measure over the next second.
/// </summary>
public sealed class StatsQueryTests
{
    [Fact]
    public void QueryStatsPrintsTheCategoryThatItMeasured()
    {
        using CliRun cli = new();

        cli.Enter("query stats gpu");

        Assert.Equal("gpu", (string?)cli.LastResult?["category"]);
    }
}
