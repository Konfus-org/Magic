using System.Text.Json.Nodes;
using Magic.Assets;
using Magic.Assets.Pipeline;
using Magic.Debugging;
using Magic.Utils;

namespace Magic.CommandLine.Commands;

/// <summary>
/// <c>query asset</c>: prints the id, the path and the type of an asset, found by its path or by its id.
/// </summary>
/// <remarks>
/// A tool that holds an id or a path reads the other from here, so that no tool reads a <c>.meta</c> itself.
/// </remarks>
internal sealed class AssetQuery(App app, AssetManager assets)
{
    [ConsoleQuery("asset", "Prints the id, the path and the type of an asset, by its path or its id")]
    public JsonObject? Describe(
        [Argument("The path of an asset under its project, gem or Magic, as Materials/Carpet.mat, or its file's name")]
            string? path = null,
        [Option("--id", "An asset's id, which gives its path and its type")] string? id = null
    )
    {
        if (!CommandLookups.IsProjectOpen(app, "look up an asset"))
            return null;

        if ((id ?? path) is not { } asked)
        {
            Log.Error("No asset was printed: give an asset's path, or its id as --id 300124.");

            return null;
        }

        Result<IndexedFile> found = CommandLookups.FindAsset(assets, asked);
        if (found.Ok)
            return CommandLookups.DescribeAsset(found.Value);

        Log.Error($"No asset was printed: {found.Error}");

        return null;
    }
}
