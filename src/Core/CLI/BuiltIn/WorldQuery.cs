using System.Linq;
using System.Text.Json.Nodes;
using Magic.Ecs;
using Magic.Media;
using Magic.Media.Pipeline;
using Magic.Utils;
using Magic.Worlds;

namespace Magic.CLI.BuiltIn;

// query world: prints the world's domains and how many entities it holds.
// The CLI path World gives what a path can give, as query World.IsPaused, and wait loaded
// holds a line until the world is there.
internal static class WorldQuery
{
    public static Command CreateCommand(Assets assets, World world) =>
        new(
            "query world",
            "Prints the world's domains and how many entities it holds",
            _ => Result.Success<JsonObject?>(Describe(assets, world))
        );

    private static JsonObject Describe(Assets assets, World world)
    {
        int entities = 0;
        foreach (EcsChunk chunk in world.Entities.Query())
        {
            entities += chunk.Entities.Length;
        }

        return new JsonObject
        {
            ["domains"] = new JsonArray([
                .. world
                    .Domains.Select(domain => assets.FindFile(domain.Asset.Id))
                    .OfType<IndexedFile>()
                    .Select(AssetQuery.Describe),
            ]),
            ["entities"] = entities,
        };
    }
}
