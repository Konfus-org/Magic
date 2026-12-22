using System.CommandLine;
using System.Text.Json.Nodes;
using Magic.Debugging;
using Magic.Media;
using Magic.Media.Pipeline;
using Magic.Utils;

namespace Magic.CommandLine.Commands;

/// <summary>
/// <c>query asset</c>: prints the id, the path and the type of an asset, found by its path or by its id.
/// </summary>
/// <remarks>
/// A tool that holds an id or a path reads the other from here, so that no tool reads a <c>.meta</c> itself.
/// </remarks>
internal sealed class AssetQuery(App app, Assets assets)
{
    /// <summary>
    /// <c>query asset</c>, which prints what <see cref="Describe"/> gives.
    /// </summary>
    internal ConsoleQuery Create()
    {
        Argument<string?> path = new("path")
        {
            Description =
                "The path of an asset under its project, gem or Magic, as Materials/Carpet.mat, or its file's name",
            Arity = ArgumentArity.ZeroOrOne,
        };
        Option<string?> id = new("--id") { Description = "An asset's id, which gives its path and its type" };
        return new ConsoleQuery(
            "asset",
            "Prints the id, the path and the type of an asset, by its path or its id",
            parsed => Describe(parsed.GetValue(path), parsed.GetValue(id))
        )
        {
            path,
            id,
        };
    }

    private JsonObject? Describe(string? path, string? id)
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
