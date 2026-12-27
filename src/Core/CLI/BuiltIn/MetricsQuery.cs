using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using Magic.Debugging;
using Magic.Utils;

namespace Magic.CLI.BuiltIn;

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
    public static Command CreateCommand(MetricsSampler sampler)
    {
        Parameter<string> category = new(
            "category",
            "A part of the instruments' names, such as gpu; all when left out",
            MetricsSampler.All
        );
        Parameter<double?> every = new(
            "--every",
            "Log it every so many seconds, in place of one print; 0 stops the log",
            null
        );

        return new Command(
            "query metrics",
            "Prints what the meters measure over a second, or a category of it",
            (arguments, cancel) => DescribeAsync(sampler, arguments.Get(category), arguments.Get(every), cancel)
        )
        {
            Parameters = [category, every],
        };
    }

    private static async Task<Result<JsonObject?>> DescribeAsync(
        MetricsSampler sampler,
        string category,
        double? everySec,
        CancellationToken cancel
    )
    {
        if (everySec < 0)
        {
            return Result.Failure(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"--every takes a number of seconds, 0 to stop, not {everySec}."
                )
            );
        }

        if (everySec is { } seconds)
        {
            sampler.Start(category, seconds);

            return Command.Done;
        }

        // The lines after it wait for the second that it measures, so an exit does not leave before it prints.
        List<string> metrics = await sampler.SampleAsync(category, _sampleTime, cancel).ConfigureAwait(false);

        return Result.Success<JsonObject?>(
            new JsonObject
            {
                ["category"] = category,
                ["seconds"] = _sampleTime.TotalSeconds,
                ["metrics"] = new JsonArray([.. metrics.Select(line => JsonValue.Create(line))]),
            }
        );
    }
}
