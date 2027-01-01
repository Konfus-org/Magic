using System.Linq;
using System.Text.Json.Nodes;
using Magic.Gem;
using Magic.Utils;

namespace Magic.CLI.BuiltIn;

/// <summary>
/// <c>query gems</c>: prints each gem that the run started, with its version, its author and what it provides.
/// </summary>
internal static class GemsQuery
{
    public static Command CreateCommand(StartedGems gems) =>
        new(
            "query gems",
            "Prints each gem that the run started, with its version, its author and what it provides",
            _ =>
                Result.Success<JsonObject?>(
                    new JsonObject
                    {
                        ["gems"] = new JsonArray([
                            .. gems.Started.Select(static gem => new JsonObject
                            {
                                ["name"] = gem.Name,
                                ["version"] = gem.Version.ToString(3),
                                ["author"] = gem.Author,
                                ["provides"] = new JsonArray([
                                    .. gem.Registration.Parts.Select(static part =>
                                        JsonValue.Create(Services.FormatName(part.Type))
                                    ),
                                ]),
                            }),
                        ]),
                    }
                )
        );
}
