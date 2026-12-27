using Magic.Testing;
using Xunit;

namespace Magic.Tests.CLI.BuiltIn;

/// <summary>
/// <c>query metrics</c> prints what the meters measure over the next second.
/// </summary>
[Collection<ArchWorlds>]
public sealed class MetricsQueryTests
{
    [Fact]
    public void QueryMetricsPrintsTheCategoryThatItMeasured()
    {
        using CliRun cli = new();

        // The clock moves on one second a frame, so the second that the query measures passes.
        cli.Terminal.Enter("query metrics gpu");
        cli.Run.UpdateUntil(() =>
        {
            cli.Run.Time.Advance(TimeSpan.FromSeconds(1));

            return cli.Terminal.Results.Count > 0;
        });

        Assert.Equal("gpu", (string?)cli.LastResult?["category"]);
    }
}
