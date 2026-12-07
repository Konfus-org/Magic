using System.Text.Json.Nodes;
using Magic.Files;
using Magic.Projects;

namespace Magic.CommandLine.Commands;

/// <summary>
/// <c>query settings</c>: prints the settings of each gem, of a category or of one key.
/// </summary>
/// <remarks>
/// Each holds its key, its value as the settings file holds it (null when JSON cannot hold it), its summary, whether a
/// change restarts the run, whether only its gem changes it, and whether it is saved. <c>query</c> of a key or a
/// category prints the same.
/// </remarks>
internal sealed class SettingsQuery(SettingsManager settings)
{
    [ConsoleQuery("settings", "Prints the settings, a category's or one, each with its value and summary")]
    public JsonObject Describe(
        [Argument(
            "A setting's category, as Rendering, or its key, as Rendering.Resolution; all when left out",
            Name = "category-or-key"
        )]
            string? named = null
    )
    {
        JsonArray rows = [];
        foreach (SettingProperty property in settings.All)
        {
            if (
                named is not null
                && !property.Key.Equals(named, StringComparison.OrdinalIgnoreCase)
                && !property.Category.Equals(named, StringComparison.OrdinalIgnoreCase)
            )
            {
                continue;
            }

            rows.Add(
                new JsonObject
                {
                    ["key"] = property.Key,
                    ["value"] = Json.WriteNode(property.Value, property.Type) is { Ok: true } json ? json.Value : null,
                    ["summary"] = property.Summary,
                    ["requiresRestart"] = property.RequiresRestart,
                    ["isReadOnly"] = property.IsReadOnly,
                    ["isSaved"] = property.IsSaved,
                }
            );
        }

        return new() { ["settings"] = rows };
    }
}
