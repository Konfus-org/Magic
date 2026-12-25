using Magic.Testing;
using Xunit;

namespace Magic.Tests.Debugging;

/// <summary>
/// <c>query stats</c> prints what the meters measure over the next second.
/// </summary>
[Collection<ArchWorlds>]
public sealed class StatsQueryTests
{
    [Fact]
    public void QueryStatsPrintsTheCategoryThatItMeasured()
    {
        using CliRun cli = new();

        // The clock moves on one second a frame, so the second that the query measures passes.
        cli.Terminal.Enter("query stats gpu");
        cli.Run.UpdateUntil(() =>
        {
            cli.Run.Time.Advance(TimeSpan.FromSeconds(1));

            return cli.Terminal.Results.Count > 0;
        });

        Assert.Equal("gpu", (string?)cli.LastResult?["category"]);
    }
}
