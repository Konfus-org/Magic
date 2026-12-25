using System.Text.Json.Nodes;
using Magic.Debugging;
using Magic.Graphics.Graph;

namespace Magic.CommandLine.Commands;

/// <summary>
/// <c>query resources</c>: prints what Core keeps on the GPU.
/// </summary>
/// <remarks>
/// The answer comes from the render thread. When the run ends, that thread stops and does not run what waits for it, so
/// the query ends with an error at the end of the run.
/// </remarks>
internal static class ResourcesQuery
{
    /// <summary>
    /// <c>query resources</c>, which prints what <see cref="DescribeAsync"/> gives.
    /// </summary>
    /// <param name="graph">The render graph, which has the resources.</param>
    /// <param name="log">Where the query says why it has no answer.</param>
    /// <param name="lifetime">The token of the run.</param>
    public static CliQuery CreateCommand(RenderGraph graph, Log log, CancellationToken lifetime) =>
        new(
            "resources",
            "Prints the count of the GPU's named resources, the last frame's uploads, each one's bytes and each history",
            (_, _) => DescribeAsync(graph, log, lifetime)
        );

    private static async Task<JsonObject?> DescribeAsync(RenderGraph graph, Log log, CancellationToken lifetime)
    {
        try
        {
            JsonObject? answer = await graph.DescribeResourcesAsync().WaitAsync(lifetime).ConfigureAwait(false);
            if (answer is null)
                log.Error("query resources has no answer: this run has no GPU provider.");

            return answer;
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
        {
            log.Error("query resources has no answer: the run ended first.");

            return null;
        }
    }
}
