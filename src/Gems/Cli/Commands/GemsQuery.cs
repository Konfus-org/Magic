using System.Linq;
using System.Text.Json.Nodes;
using Magic.Gem;

namespace Magic.CommandLine.Commands;

/// <summary>
/// <c>query gems</c>: prints each gem that the run started, with its version, its author and what it provides.
/// </summary>
internal static class GemsQuery
{
    public static CliQuery CreateCommand(StartedGems gems) =>
        new(
            "gems",
            "Prints each gem that the run started, with its version, its author and what it provides",
            _ => new JsonObject
            {
                ["gems"] = new JsonArray([
                    .. gems.All.Select(static gem => new JsonObject
                    {
                        ["name"] = gem.Name,
                        ["version"] = gem.Version.ToString(3),
                        ["author"] = gem.Author,
                        ["provides"] = new JsonArray([.. gem.Provides.Select(static type => JsonValue.Create(type))]),
                    }),
                ]),
            }
        );
}
