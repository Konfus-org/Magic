using System.CommandLine;
using System.Text.Json.Nodes;
using Magic.Files;
using Magic.Projects;

namespace Magic.CommandLine.Commands;

/// <summary>
/// <c>query settings</c>: prints the settings of each gem, of a category and the categories under it, or of one key.
/// </summary>
/// <remarks>
/// Each holds its key, its value as the settings file holds it (null when JSON cannot hold it), its summary, whether a
/// change restarts the run, whether only its gem changes it, and whether it is saved. <c>query</c> of a key or a
/// category prints the same.
/// </remarks>
internal static class SettingsQuery
{
    /// <summary>
    /// <c>query settings</c>, which prints what <see cref="Describe"/> gives.
    /// </summary>
    public static CliQuery Create(Settings settings, JsonDialect json)
    {
        Argument<string?> named = new("category-or-key")
        {
            Description = "A setting's category, as Rendering, or its key, as Rendering.Resolution; all when left out",
            Arity = ArgumentArity.ZeroOrOne,
        };

        return new CliQuery(
            "settings",
            "Prints the settings, a category's or one, each with its value",
            parsed => Describe(settings, json, parsed.GetValue(named))
        )
        {
            named,
        };
    }

    public static JsonObject Describe(Settings settings, JsonDialect json, string? named)
    {
        JsonArray rows = [];
        foreach (SettingProperty property in settings.All)
        {
            if (
                named is not null
                && !property.Key.Equals(named, StringComparison.OrdinalIgnoreCase)
                && !SettingPaths.IsIn(property.Category, named)
            )
            {
                continue;
            }

            rows.Add(
                new JsonObject
                {
                    ["key"] = property.Key,
                    ["value"] = json.WriteNode(property.Value, property.Type) is { Ok: true } value
                        ? value.Value
                        : null,
                    ["requiresRestart"] = property.RequiresRestart,
                    ["isReadOnly"] = property.IsReadOnly,
                    ["isSaved"] = property.IsSaved,
                }
            );
        }

        return new() { ["settings"] = rows };
    }
}
