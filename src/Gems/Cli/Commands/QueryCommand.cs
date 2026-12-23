using System.CommandLine;
using System.Text.Json.Nodes;
using Magic.Debugging;
using Magic.Files;
using Magic.Projects;
using Magic.Utils;
using Magic.Worlds;

namespace Magic.CommandLine.Commands;

/// <summary>
/// <c>query</c>: prints what the run knows about a subject, or the value at a path that <c>set</c> takes, as one JSON
/// object.
/// </summary>
/// <remarks>
/// A subject is a command under it, as <c>query domain</c>. A first word that is no subject is a path: the key of a
/// setting or a member of its value, the category of settings, or a value of an entity. A tool reads the JSON instead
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
        App app,
        Settings settings,
        SettingsQuery settingsQuery,
        IFileSystem files,
        World world,
        Option<string> output,
        ITerminal terminal
    )
    {
        Argument<string?> path = new("path")
        {
            Description =
                "A path that set takes: a setting's key, as Window.Title, then its members; or a category of settings, as Rendering; or the entity a tag or an id, then the component and its members",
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
        query.SetAction(parsed => Read(parsed.GetValue(path), parsed.GetValue(output)));

        return query;

        void Read(string? what, string? file)
        {
            if (what is null)
            {
                Log.Error("query takes a subject, as query domain, or a path that set takes, as query Rendering.");

                return;
            }

            // A setting's key or a member of its value first, as set finds a setting before an entity.
            if (SettingPaths.Find(settings, what) is { } found)
            {
                Result<JsonNode?> value = SettingPaths.Read(found.Property, found.Members);
                if (value.Ok)
                    CommandLookups.Print(
                        terminal,
                        files,
                        file,
                        new JsonObject { ["path"] = what, ["value"] = value.Value },
                        "The value is in"
                    );
                else
                    Log.Error($"{what} was not read: {value.Error}");

                return;
            }

            // Else each setting of a category.
            JsonObject rows = settingsQuery.Describe(what);
            if (rows["settings"] is JsonArray { Count: > 0 })
            {
                CommandLookups.Print(terminal, files, file, rows, "The settings are in");

                return;
            }

            // Else the value at the path on each entity it names, or why there is none.
            if (!CommandLookups.IsProjectOpen(app, $"query {what} in"))
                return;

            Result<JsonArray> read = EntityPaths.Read(world, what);
            if (!read.Ok)
            {
                Log.Error($"{what} was not read: {read.Error}");

                return;
            }

            JsonObject values = new() { ["path"] = what, ["values"] = read.Value };
            CommandLookups.Print(terminal, files, file, values, "The values are in");
        }
    }
}
