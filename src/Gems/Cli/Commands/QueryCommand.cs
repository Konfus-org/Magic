using System.CommandLine;
using System.Text.Json.Nodes;
using Magic.Debugging;
using Magic.Files;
using Magic.Media;
using Magic.Media.Pipeline;
using Magic.Setting;
using Magic.Threading;
using Magic.Utils;
using Magic.Worlds;

namespace Magic.CommandLine.Commands;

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
    /// The <c>--out</c> option of <c>query</c>, which each subject under it reads.
    /// </summary>
    public static Option<string> CreateOutput() =>
        new("--out")
        {
            Description = "Write the JSON to this file; without it, the JSON goes to standard output",
            Recursive = true,
        };

    public static Command CreateCommand(
        Settings settings,
        IFileSystem files,
        World world,
        JsonDialect json,
        App app,
        Assets assets,
        Threads threads,
        Option<string> output,
        ITerminal terminal,
        Log log
    )
    {
        Argument<string?> path = new("path")
        {
            Description =
                "A path that set takes: a setting's key, as Window.Title, then its members; or a category of settings, as Rendering; or the entity a tag or an id, then the component and its members; or the asset its path or its id, then its members",
            Arity = ArgumentArity.ZeroOrOne,
        };
        Command query = new(
            "query",
            "Prints what the run knows about a subject, or the value at a path that set takes, as JSON"
        )
        {
            path,
            output,
        };
        query.SetAction((parsed, cancel) => ReadAsync(parsed.GetValue(path), parsed.GetValue(output)));

        return query;

        async Task ReadAsync(string? what, string? file)
        {
            if (what is null)
            {
                log.Error("query takes a subject, as query domain, or a path that set takes, as query Rendering.");

                return;
            }

            // A setting's key or a member of its value first, as set finds a setting before an entity.
            if (SettingPaths.Find(settings, what) is { } found)
            {
                PrintValue(what, SettingPaths.Read(json, found.Property, found.Members), file);

                return;
            }

            // Else each setting of a category.
            JsonObject rows = SettingsQuery.Describe(settings, json, what);
            if (rows["settings"] is JsonArray { Count: > 0 })
            {
                PrintAnswer(terminal, files, json, file, rows, "The settings are in", log);

                return;
            }

            // Else the value at the path on each entity it names, or why there is none.
            Result<JsonArray> read = EntityPaths.Read(world, json, what);

            // Else a value of the asset that the path names before its members, in the order in which set looks.
            if (!read.Ok && CommandLookups.FindAssetPath(assets, what) is { } asset)
            {
                PrintValue(what, await ReadAssetAsync(asset.Asset, asset.Members).ConfigureAwait(false), file);

                return;
            }

            if (!read.Ok)
            {
                log.Error($"{what} was not read: {read.Error}");

                return;
            }

            JsonObject values = new() { ["path"] = what, ["values"] = read.Value };
            PrintAnswer(terminal, files, json, file, values, "The values are in", log);
        }

        void PrintValue(string what, Result<JsonNode?> value, string? file)
        {
            if (!value.Ok)
            {
                log.Error($"{what} was not read: {value.Error}");

                return;
            }

            JsonObject answer = new() { ["path"] = what, ["value"] = value.Value };
            PrintAnswer(terminal, files, json, file, answer, "The value is in", log);
        }

        // Reads on the game thread, where set changes an asset.
        async Task<Result<JsonNode?>> ReadAssetAsync(IndexedFile asset, string[] members)
        {
            Result<object> loaded = await assets
                .LoadAsync(asset.Id, terminal.Progress, app.Lifetime)
                .ConfigureAwait(false);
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
    /// Writes <paramref name="answer"/> to <paramref name="file"/>, or to standard output when no file is named.
    /// </summary>
    /// <remarks>
    /// A file gets the JSON indented, for a person to read, and <paramref name="what"/> says in the log what is in it.
    /// </remarks>
    public static void PrintAnswer(
        ITerminal terminal,
        IFileSystem files,
        JsonDialect json,
        string? file,
        JsonObject answer,
        string what,
        Log log
    )
    {
        string text = answer.ToJsonString(json.Indented);
        if (file is null)
        {
            terminal.WriteResult(text);

            return;
        }

        Result written = files.Write(file, text);
        if (written.Ok)
            log.Info($"{what} {file}.");
        else
            log.Error($"{file} was not written: {written.Error}");
    }
}
