using System.Text.Json.Nodes;
using Magic.Files;
using Magic.Media;
using Magic.Media.Pipeline;
using Magic.Setting;
using Magic.Threading;
using Magic.Utils;
using Magic.Worlds;

namespace Magic.CLI.BuiltIn;

/// <summary>
/// <c>query</c>: prints what the run knows about a subject, or the value at a path that <c>set</c> takes, as one JSON
/// object.
/// </summary>
/// <remarks>
/// A subject is a command under it, as <c>query domain</c>. A first word that is no subject is a path: the key of a
/// setting or a member of its value, a category of settings, a value of an entity or a value of an asset. A tool
/// reads the JSON instead of working the values out again, and <c>--out</c> writes it to a file.
/// </remarks>
internal static class QueryCommand
{
    /// <summary>
    /// The file that gets the answer in place of the terminal, which each command under <c>query</c> takes too.
    /// </summary>
    public static Parameter<string?> Output { get; } =
        new("--out", "Write the JSON to this file; without it, the JSON goes to standard output", null)
        {
            IsShared = true,
        };

    public static Command CreateCommand(
        Settings settings,
        JsonFormat json,
        Assets assets,
        World world,
        Threads threads,
        IProgress<LoadProgress> progress
    )
    {
        Parameter<string?> path = new(
            "path",
            "A path that set takes: a setting's key, as Window.Title, then its members; or a category of settings, as Rendering; or the entity a tag or an id, then the component and its members; or the asset its path or its id, then its members",
            null
        );

        return new Command(
            "query",
            "Prints what the run knows about a subject, or the value at a path that set takes, as JSON",
            (arguments, cancel) => ReadAsync(arguments.Get(path), cancel)
        )
        {
            Parameters = [path, Output],
        };

        async Task<Result<JsonObject?>> ReadAsync(string? what, CancellationToken cancel)
        {
            if (what is null)
            {
                return Result.Failure(
                    "query takes a subject, as query domain, or a path that set takes, as query Rendering."
                );
            }

            // A setting's key or a member of its value first, as set finds a setting before an entity.
            if (SettingPaths.Find(settings, what) is { } found)
                return AnswerValue(what, SettingPaths.Read(json, found.Property, found.Members));

            // Else each setting of a category.
            JsonObject rows = SettingsQuery.Describe(settings, json, what);
            if (rows["settings"] is JsonArray { Count: > 0 })
                return Result.Success<JsonObject?>(rows);

            // Else the value at the path on each entity it names, or why there is none.
            Result<JsonArray> read = EntityPaths.Read(world.Entities, json, what);

            // Else a value of the asset that the path names before its members, in the order in which set looks.
            if (!read.Ok && CommandLookups.FindAssetPath(assets, what) is { } asset)
                return AnswerValue(
                    what,
                    await ReadAssetAsync(asset.Asset, asset.Members, cancel).ConfigureAwait(false)
                );

            if (!read.Ok)
                return Result.Failure($"{what} was not read: {read.Error}");

            return Result.Success<JsonObject?>(new JsonObject { ["path"] = what, ["values"] = read.Value });
        }

        Result<JsonObject?> AnswerValue(string what, Result<JsonNode?> value) =>
            value.Ok
                ? Result.Success<JsonObject?>(new JsonObject { ["path"] = what, ["value"] = value.Value })
                : Result.Failure($"{what} was not read: {value.Error}");

        // Reads on the game thread, where set changes an asset.
        async Task<Result<JsonNode?>> ReadAssetAsync(IndexedFile asset, string[] members, CancellationToken cancel)
        {
            Result<object> loaded = await assets.LoadAsync(asset.Id, progress, cancel).ConfigureAwait(false);
            await threads.Enter(EngineThread.Game);
            if (!loaded.Ok)
                return Result.Failure(loaded.Error);

            return EntityPaths.ReadNode(json, loaded.Value, loaded.Value.GetType(), members);
        }
    }
}
