using System.CommandLine;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using Magic.Debugging;

namespace Magic.CommandLine.Commands;

/// <summary>
/// <c>query metrics [category]</c>: prints what the meters measure over the next second.
/// </summary>
/// <remarks>
/// With a category, such as gpu, it prints only each instrument whose name has the category in it. With
/// <c>--every</c>, it logs the values each so many seconds instead, and 0 stops that log.
/// </remarks>
internal static class MetricsQuery
{
    // How long one print measures for, so rates have something to be rates of.
    private static readonly TimeSpan _sampleTime = TimeSpan.FromSeconds(1);

    /// <summary>
    /// <c>query metrics</c>, which prints what <see cref="DescribeAsync"/> gives.
    /// </summary>
    public static CliQuery CreateCommand(MetricsSampler sampler, Log log)
    {
        Argument<string> category = new("category")
        {
            Description = "A part of the instruments' names, such as gpu; all when left out",
            Arity = ArgumentArity.ZeroOrOne,
            DefaultValueFactory = _ => MetricsSampler.All,
        };
        Option<double?> every = new("--every")
        {
            Description = "Log it every so many seconds, in place of one print; 0 stops the log",
        };

        return new CliQuery(
            "metrics",
            "Prints what the meters measure over a second, or a category of it",
            (parsed, _) => DescribeAsync(sampler, parsed.GetRequiredValue(category), parsed.GetValue(every), log)
        )
        {
            category,
            every,
        };
    }

    private static async Task<JsonObject?> DescribeAsync(
        MetricsSampler sampler,
        string category,
        double? everySec,
        Log log
    )
    {
        if (everySec < 0)
        {
            log.Error(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"--every takes a number of seconds, 0 to stop, not {everySec}."
                )
            );

            return null;
        }

        if (everySec is { } seconds)
        {
            sampler.Start(category, seconds);

            return null;
        }

        // The lines after it wait for the second that it measures, so an exit does not leave before it prints.
        List<string> metrics = await sampler
            .SampleAsync(category, _sampleTime, CancellationToken.None)
            .ConfigureAwait(false);

        return new JsonObject
        {
            ["category"] = category,
            ["seconds"] = _sampleTime.TotalSeconds,
            ["metrics"] = new JsonArray([.. metrics.Select(line => JsonValue.Create(line))]),
        };
    }
}
