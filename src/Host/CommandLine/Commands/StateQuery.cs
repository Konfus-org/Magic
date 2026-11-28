using System.Collections.Immutable;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Magic.Configuration;
using Magic.Files;
using Magic.Utils;

namespace Magic.CommandLine.Commands;

/// <summary>
/// <c>query state</c>: prints the runtime state of each part, of a category or of one path, as <c>query settings</c>
/// prints the settings.
/// </summary>
internal sealed class StateQuery(RuntimeStates states, IFileSystem files)
{
    /// <remarks>
    /// A property holds its path, its value, the summary of its doc comment, and whether <c>set</c> can write it.
    /// </remarks>
    [ConsoleQuery(
        "state",
        "Prints the runtime state of the parts, a category's or one, each with its value, summary and whether set writes it"
    )]
    public JsonObject Describe(
        [Argument("A category, as Window, or a path, as Window.Title; all when left out", Name = "category-or-path")]
            string? named = null
    )
    {
        JsonArray rows = [];
        foreach (RuntimeState state in states.All.OrderBy(state => state.Category, StringComparer.Ordinal))
        {
            ImmutableDictionary<string, string> summaries = DocComments.ReadSummaries(files, state.Type);
            foreach (RuntimeProperty property in state.Properties)
            {
                string path = $"{state.Category}.{property.Name}";
                if (
                    named is not null
                    && !named.Equals(state.Category, StringComparison.OrdinalIgnoreCase)
                    && !named.Equals(path, StringComparison.OrdinalIgnoreCase)
                )
                    continue;

                Result<JsonElement> value = Json.Write(property.Info.GetValue(state.Value), property.Info.PropertyType);
                rows.Add(
                    new JsonObject
                    {
                        ["path"] = path,
                        ["value"] = value.Ok ? JsonNode.Parse(value.Value.GetRawText()) : null,
                        ["summary"] = summaries.GetValueOrDefault(property.Info.Name, string.Empty),
                        ["isSettable"] = property.IsSettable,
                    }
                );
            }
        }

        return new() { ["state"] = rows };
    }
}
