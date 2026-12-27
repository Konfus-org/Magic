using System.Text.Json.Nodes;
using Magic.Media;
using Magic.Media.Pipeline;
using Magic.Utils;

namespace Magic.CLI.BuiltIn;

/// <summary>
/// <c>query asset</c>: prints the id, the path and the type of an asset, found by its path, its id or its name.
/// </summary>
/// <remarks>
/// A tool that holds an id or a path reads the other from here, so that no tool reads a <c>.meta</c> itself.
/// </remarks>
internal static class AssetQuery
{
    /// <summary>
    /// <c>query asset</c>, which prints what <see cref="Describe(Assets, string?, string?)"/> gives.
    /// </summary>
    public static Command CreateCommand(Assets assets)
    {
        Parameter<string?> path = new(
            "path",
            "The path, the id or the name of an asset; the path starts with the name of its project, its gem or Magic, as Samples/Materials/Carpet.mat",
            null
        );
        Parameter<string?> id = new("--id", "An asset's id, which gives its path and its type", null);

        return new Command(
            "query asset",
            "Prints the id, the path and the type of an asset, by its path, its id or its name",
            arguments => Describe(assets, arguments.Get(path), arguments.Get(id))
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

    private static Result<JsonObject?> Describe(Assets assets, string? path, string? id)
    {
        if ((id ?? path) is not { } asked)
            return Result.Failure("No asset was printed: give the path, the id or the name of an asset.");

        Result<IndexedFile> found = CommandLookups.FindAsset(assets, asked);

        return found.Ok
            ? Result.Success<JsonObject?>(Describe(found.Value))
            : Result.Failure($"No asset was printed: {found.Error}");
    }
}
