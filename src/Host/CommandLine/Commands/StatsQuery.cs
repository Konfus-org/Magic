using System.Linq;
using System.Text.Json.Nodes;
using Magic.Debugging;

namespace Magic.CommandLine.Commands;

/// <summary>
/// <c>query stats [category]</c>: prints what the meters measure over the next second.
/// </summary>
/// <remarks>
/// With a category, such as gpu, it prints only each instrument whose name has the category in it. With
/// <c>--every</c>, it logs the values each so many seconds instead, and 0 stops that log.
/// </remarks>
internal static class StatsQuery
{
    /// <summary>
    /// How long one print measures for, so rates have something to be rates of.
    /// </summary>
    private static readonly TimeSpan _sampleTime = TimeSpan.FromSeconds(1);

    [ConsoleQuery("stats", "Prints what the meters measure over a second, or a category of it")]
    public static async Task<JsonObject?> DescribeAsync(
        [Argument("A part of the instruments' names, such as gpu; all when left out")] string category = MetricsLog.All,
        [Option("--every", "Log it every so many seconds, in place of one print; 0 stops the log")] double? every = null
    )
    {
        if (every < 0)
        {
            Log.Error($"--every takes a number of seconds, 0 to stop, not {every}.");

            return null;
        }

        if (every is { } seconds)
        {
            MetricsLog.Start(category, seconds);

            return null;
        }

        // The lines after it wait for the second that it measures, so an exit does not leave before it prints.
        string stats = await MetricsLog
            .SampleAsync(category, _sampleTime, CancellationToken.None)
            .ConfigureAwait(false);

        // The first line says the category and the time; each line after it is one instrument, as the log has it.
        return new JsonObject
        {
            ["category"] = category,
            ["seconds"] = _sampleTime.TotalSeconds,
            ["stats"] = new JsonArray([.. stats.Split('\n').Skip(1).Select(line => JsonValue.Create(line))]),
        };
    }
}
