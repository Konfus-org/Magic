using System.CommandLine;
using System.Text.Json.Nodes;
using Magic.Debugging;
using Magic.Files;
using Magic.Media;
using Magic.Media.Pipeline;
using Magic.Projects;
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
/// setting or a member of its value, the category of settings, a value of an entity or a value of an asset. A tool reads the JSON instead
/// of working the values out again, and <c>--out</c> writes it to a file.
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

    public static Command Create(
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
                Result<JsonNode?> value = SettingPaths.Read(json, found.Property, found.Members);
                if (value.Ok)
                {
                    CommandLookups.Print(
                        terminal,
                        files,
                        json,
                        file,
                        new JsonObject { ["path"] = what, ["value"] = value.Value },
                        "The value is in",
                        log
                    );
                }
                else
                    log.Error($"{what} was not read: {value.Error}");

                return;
            }

            // Else each setting of a category.
            JsonObject rows = SettingsQuery.Describe(settings, json, what);
            if (rows["settings"] is JsonArray { Count: > 0 })
            {
                CommandLookups.Print(terminal, files, json, file, rows, "The settings are in", log);

                return;
            }

            // Else the value at the path on each entity it names, or why there is none.
            Result<JsonArray> read = EntityPaths.Read(world, json, what);

            // Else a value of the asset that the path names before its members, in the order in which set looks.
            if (!read.Ok && CommandLookups.FindAssetPath(assets, what) is { } asset)
            {
                Result<JsonNode?> value = await ReadAssetAsync(asset.Asset, asset.Members).ConfigureAwait(false);
                if (value.Ok)
                {
                    CommandLookups.Print(
                        terminal,
                        files,
                        json,
                        file,
                        new JsonObject { ["path"] = what, ["value"] = value.Value },
                        "The value is in",
                        log
                    );
                }
                else
                    log.Error($"{what} was not read: {value.Error}");

                return;
            }

            if (!read.Ok)
            {
                log.Error($"{what} was not read: {read.Error}");

                return;
            }

            JsonObject values = new() { ["path"] = what, ["values"] = read.Value };
            CommandLookups.Print(terminal, files, json, file, values, "The values are in", log);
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
}
