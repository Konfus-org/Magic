using System.Text.Json.Nodes;
using Magic.Debugging;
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
/// setting or a member of its value, the category of settings, a value of an entity or a value of an asset. A tool reads
/// the JSON instead of working the values out again, and <c>--out</c> writes it to a file.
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
        IFileSystem files,
        JsonDialect json,
        Assets assets,
        World world,
        Threads threads,
        IProgress<LoadProgress> progress,
        Log log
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
            (arguments, cancel) => ReadAsync(arguments.Get(path), arguments.Get(Output), cancel)
        )
        {
            Parameters = [path, Output],
        };

        async Task<Result<JsonObject?>> ReadAsync(string? what, string? file, CancellationToken cancel)
        {
            if (what is null)
            {
                return Result.Failure(
                    "query takes a subject, as query domain, or a path that set takes, as query Rendering."
                );
            }

            // A setting's key or a member of its value first, as set finds a setting before an entity.
            if (SettingPaths.Find(settings, what) is { } found)
                return AnswerValue(what, SettingPaths.Read(json, found.Property, found.Members), file);

            // Else each setting of a category.
            JsonObject rows = SettingsQuery.Describe(settings, json, what);
            if (rows["settings"] is JsonArray { Count: > 0 })
                return Answer(rows, "The settings are in", file);

            // Else the value at the path on each entity it names, or why there is none.
            Result<JsonArray> read = EntityPaths.Read(world, json, what);

            // Else a value of the asset that the path names before its members, in the order in which set looks.
            if (!read.Ok && CommandLookups.FindAssetPath(assets, what) is { } asset)
                return AnswerValue(
                    what,
                    await ReadAssetAsync(asset.Asset, asset.Members, cancel).ConfigureAwait(false),
                    file
                );

            if (!read.Ok)
                return Result.Failure($"{what} was not read: {read.Error}");

            JsonObject values = new() { ["path"] = what, ["values"] = read.Value };

            return Answer(values, "The values are in", file);
        }

        Result<JsonObject?> AnswerValue(string what, Result<JsonNode?> value, string? file) =>
            value.Ok
                ? Answer(new() { ["path"] = what, ["value"] = value.Value }, "The value is in", file)
                : Result.Failure($"{what} was not read: {value.Error}");

        // The answer, or none when it goes to a file.
        Result<JsonObject?> Answer(JsonObject answer, string what, string? file)
        {
            if (file is null)
                return Result.Success<JsonObject?>(answer);

            Result written = WriteAnswer(files, json, file, answer, what, log);

            return written.Ok ? Command.Done : Result.Failure(written.Error);
        }

        // Reads on the game thread, where set changes an asset.
        async Task<Result<JsonNode?>> ReadAssetAsync(IndexedFile asset, string[] members, CancellationToken cancel)
        {
            Result<object> loaded = await assets.LoadAsync(asset.Id, progress, cancel).ConfigureAwait(false);
            await threads.Enter(EngineThread.Game);
            if (!loaded.Ok)
                return Result.Failure(loaded.Error);

            Result<(object Value, Type Type)> member = EntityPaths.ReadMembers(
                json,
                loaded.Value,
                loaded.Value.GetType(),
                members
            );

            return member.Ok ? json.WriteNode(member.Value.Value, member.Value.Type) : Result.Failure(member.Error);
        }
    }

    /// <summary>
    /// Writes <paramref name="answer"/> to <paramref name="file"/>, indented for a person to read, or gives why it was
    /// not written. <paramref name="what"/> says in the log what is in the file.
    /// </summary>
    public static Result WriteAnswer(
        IFileSystem files,
        JsonDialect json,
        string file,
        JsonObject answer,
        string what,
        Log log
    )
    {
        Result written = files.WriteText(file, answer.ToJsonString(json.Indented));
        if (!written.Ok)
            return Result.Failure($"{file} was not written: {written.Error}");

        log.Info($"{what} {file}.");

        return Result.Success();
    }
}
