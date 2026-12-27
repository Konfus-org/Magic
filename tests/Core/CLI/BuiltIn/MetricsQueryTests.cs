using System.Linq;
using Magic.Testing;
using Xunit;

namespace Magic.Tests.CLI.BuiltIn;

/// <summary>
/// <c>query metrics</c> prints what the meters measure over the next second.
/// </summary>
public sealed class MetricsQueryTests
{
    [Fact]
    public void QueryMetricsPrintsWhatTheCategoryMeasuredInTheSecond()
    {
        using CliRun cli = new();

        // The second that the query measures passes in several frames, and each of them runs the hooks.
        cli.Terminal.Enter("query metrics hook");
        cli.Run.UpdateUntil(() =>
        {
            cli.Run.Time.Advance(TimeSpan.FromMilliseconds(100));

            return cli.Terminal.Results.Count > 0;
        });

        Assert.Contains(
            (cli.LastResult?["metrics"]?.AsArray() ?? []).Select(static line => (string?)line ?? string.Empty),
            static line => line.Contains("Core Update", StringComparison.Ordinal)
        );
    }
}
