using System.CommandLine;
using System.Text.Json.Nodes;
using Magic.Debugging;
using Magic.Files;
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
internal static class AssetQuery
{
    /// <summary>
    /// <c>query asset</c>, which prints what <see cref="Describe"/> gives.
    /// </summary>
    public static CliQuery CreateCommand(Assets assets, Log log)
    {
        Argument<string?> path = new("path")
        {
            Description =
                "The path of an asset from the name of its project, its gem or Magic, as Samples/Materials/Carpet.mat, or its file's name",
            Arity = ArgumentArity.ZeroOrOne,
        };
        Option<string?> id = new("--id") { Description = "An asset's id, which gives its path and its type" };

        return new CliQuery(
            "asset",
            "Prints the id, the path and the type of an asset, by its path or its id",
            parsed => Describe(assets, parsed.GetValue(path), parsed.GetValue(id), log)
        )
        {
            path,
            id,
        };
    }

    /// <summary>
    /// Prints <paramref name="asset"/> to standard output, as each command that makes or imports one does.
    /// </summary>
    public static void PrintAsset(ITerminal terminal, JsonDialect json, IndexedFile asset) =>
        terminal.WriteResult(DescribeAsset(asset).ToJsonString(json.Options));

    /// <summary>
    /// The id, the path and the type of <paramref name="asset"/>, as each command that names an asset prints them.
    /// </summary>
    public static JsonObject DescribeAsset(IndexedFile asset) =>
        new()
        {
            ["id"] = asset.Id,
            ["path"] = asset.Path,
            ["type"] = asset.Type,
        };

    private static JsonObject? Describe(Assets assets, string? path, string? id, Log log)
    {
        if ((id ?? path) is not { } asked)
        {
            log.Error("No asset was printed: give an asset's path, or its id as --id 300124.");

            return null;
        }

        Result<IndexedFile> found = CommandLookups.FindAsset(assets, asked);
        if (found.Ok)
            return DescribeAsset(found.Value);

        log.Error($"No asset was printed: {found.Error}");

        return null;
    }
}
