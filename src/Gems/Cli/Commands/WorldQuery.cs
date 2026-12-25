using System.Linq;
using System.Text.Json.Nodes;
using Magic.Ecs;
using Magic.Media;
using Magic.Media.Pipeline;
using Magic.Worlds;

namespace Magic.CommandLine.Commands;

/// <summary>
/// <c>query world</c>: prints the world's domains and how many entities it holds.
/// </summary>
/// <remarks>
/// The CLI path <c>World</c> gives what a path can give, as <c>query World.IsPaused</c>, and <c>wait loaded</c>
/// holds a line until the world is there.
/// </remarks>
internal static class WorldQuery
{
    /// <summary>
    /// <c>query world</c>, which prints what <see cref="Describe"/> gives.
    /// </summary>
    public static CliQuery CreateCommand(Assets assets, World world) =>
        new("world", "Prints the world's domains and how many entities it holds", _ => Describe(assets, world));

    private static JsonObject Describe(Assets assets, World world)
    {
        int entities = 0;
        foreach (EcsChunk chunk in world.Query())
        {
            entities += chunk.Entities.Length;
        }

        return new JsonObject
        {
            ["domains"] = new JsonArray([
                .. world
                    .Domains.Select(domain => assets.FindFile(domain.Id))
                    .OfType<IndexedFile>()
                    .Select(CommandLookups.DescribeAsset),
            ]),
            ["entities"] = entities,
        };
    }
}
