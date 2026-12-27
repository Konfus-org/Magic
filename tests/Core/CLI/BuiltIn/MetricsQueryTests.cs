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

    [Fact]
    public void QueryMetricsWithAnIntervalLogsTheCategoryAfterEachInterval()
    {
        using CliRun cli = new();

        cli.Enter("query metrics hook --every 2");
        cli.Run.Time.Advance(TimeSpan.FromSeconds(2));
        cli.Run.UpdateUntil(() => HasLogged(cli));

        Assert.Contains(cli.Run.Logged.Messages, static line => line.Contains("over 2 s", StringComparison.Ordinal));
    }

    [Fact]
    public void QueryMetricsWithAnIntervalOfZeroStopsTheLog()
    {
        using CliRun cli = new();
        cli.Enter("query metrics hook --every 2");

        cli.Enter("query metrics hook --every 0");
        cli.Run.Time.Advance(TimeSpan.FromSeconds(2));
        cli.Enter("wait 5");

        Assert.False(HasLogged(cli));
    }

    [Fact]
    public void QueryMetricsWithANegativeIntervalFailsWithTheOption()
    {
        using CliRun cli = new();

        cli.Enter("query metrics --every -1");

        Assert.Contains("--every", Assert.Single(cli.Errors), StringComparison.Ordinal);
    }

    [Fact]
    public void QueryMetricsOfTheLoadsPrintsAtOnceWhatTheLoadsMeasured()
    {
        using CliRun cli = new(Scene.Assets, Scene.Register);
        cli.Enter("open Yard");
        cli.Run.Time.Advance(TimeSpan.FromSeconds(1));

        cli.Enter("query metrics load");

        Assert.Contains(
            (cli.LastResult?["metrics"]?.AsArray() ?? []).Select(static line => (string?)line ?? string.Empty),
            static line =>
                line.Contains("Domain import:", StringComparison.Ordinal)
                && line.Contains(" 1/s", StringComparison.Ordinal)
        );
    }

    private static bool HasLogged(CliRun cli) =>
        cli.Run.Logged.Messages.Any(static line => line.Contains("Metrics, hook", StringComparison.Ordinal));
}
