using System.Text.Json.Nodes;
using Magic.Media;
using Magic.Media.Pipeline;
using Magic.Utils;

namespace Magic.CLI.BuiltIn;

/// <summary>
/// <c>query asset</c>: prints the id, the path and the type of an asset, found by its path or by its id.
/// </summary>
/// <remarks>
/// A tool that holds an id or a path reads the other from here, so that no tool reads a <c>.meta</c> itself.
/// </remarks>
internal static class AssetQuery
{
    /// <summary>
    /// <c>query asset</c>, which prints what <see cref="Find"/> gives.
    /// </summary>
    public static Command CreateCommand(Assets assets)
    {
        Parameter<string?> path = new(
            "path",
            "The path of an asset from the name of its project, its gem or Magic, as Samples/Materials/Carpet.mat, or its file's name",
            null
        );
        Parameter<string?> id = new("--id", "An asset's id, which gives its path and its type", null);

        return new Command(
            "query asset",
            "Prints the id, the path and the type of an asset, by its path or its id",
            arguments => Find(assets, arguments.Get(path), arguments.Get(id))
        )
        {
            Parameters = [path, id],
        };
    }

    /// <summary>
    /// The id, the path and the type of <paramref name="asset"/>, as each command that names an asset prints them.
    /// </summary>
    public static JsonObject Describe(IndexedFile asset) =>
        new()
        {
            ["id"] = asset.Id,
            ["path"] = asset.Path,
            ["type"] = asset.Type,
        };

    private static Result<JsonObject?> Find(Assets assets, string? path, string? id)
    {
        if ((id ?? path) is not { } asked)
            return Result.Failure("No asset was printed: give an asset's path, or its id as --id 300124.");

        Result<IndexedFile> found = CommandLookups.FindAsset(assets, asked);

        return found.Ok
            ? Result.Success<JsonObject?>(Describe(found.Value))
            : Result.Failure($"No asset was printed: {found.Error}");
    }
}
