using System.Text.Json.Nodes;
using Magic.Graphics.Graph;
using Magic.Utils;

namespace Magic.CLI.BuiltIn;

// query resources: prints what Core keeps on the GPU.
// The answer comes from the render thread. When the run ends, that thread stops and does not run what waits for it, so
// the query ends with an error at the end of the run.
internal static class ResourcesQuery
{
    public static Command CreateCommand(RenderGraph graph) =>
        new(
            "query resources",
            "Prints the count of the GPU's named resources, each history, and each resource that a feature keeps",
            (_, cancel) => DescribeAsync(graph, cancel)
        );

    private static async Task<Result<JsonObject?>> DescribeAsync(RenderGraph graph, CancellationToken cancel)
    {
        if (graph.Gpu is not { } gpu)
            return Result.Failure("query resources has no answer: this run has no GPU provider.");

        return Result.Success<JsonObject?>(await gpu.DescribeAsync().WaitAsync(cancel).ConfigureAwait(false));
    }
}
