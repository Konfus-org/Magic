using System.Text.Json.Nodes;
using Magic.Graphics.Graph;
using Magic.Utils;

namespace Magic.CLI.BuiltIn;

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
    /// <param name="lifetime">The token of the run.</param>
    public static Command CreateCommand(RenderGraph graph, CancellationToken lifetime) =>
        new(
            "query resources",
            "Prints the count of the GPU's named resources, the last frame's uploads, each one's bytes and each history",
            (_, _) => DescribeAsync(graph, lifetime)
        );

    private static async Task<Result<JsonObject?>> DescribeAsync(RenderGraph graph, CancellationToken lifetime)
    {
        if (graph.Gpu is not { } gpu)
            return Result.Failure("query resources has no answer: this run has no GPU provider.");

        try
        {
            return Result.Success<JsonObject?>(await gpu.DescribeAsync().WaitAsync(lifetime).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
        {
            return Result.Failure("query resources has no answer: the run ended first.");
        }
    }
}
