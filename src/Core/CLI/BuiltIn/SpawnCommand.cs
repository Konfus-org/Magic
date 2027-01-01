using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text.Json.Nodes;
using Magic.Ecs;
using Magic.Media;
using Magic.Resources.Components;
using Magic.Utils;
using Magic.Worlds;

namespace Magic.CLI.BuiltIn;

/// <summary>
/// <c>spawn</c>: puts a domain, by its path, its id or its name, in the world at x y z, or a few metres in
/// front of the player.
/// </summary>
/// <remarks>
/// It holds <c>wait loaded</c> while the domain comes, and prints the ids of the entities that it made as JSON.
/// </remarks>
internal static class SpawnCommand
{
    // How far in front of the player a domain spawned without a place goes.
    private const float SpawnAheadMeters = 3;

    public static Command CreateCommand(Assets assets, World world)
    {
        Parameter<string> name = new("domain", "The path, the id or the name of the domain");
        Parameter<string[]> where = new("at", "x y z; none for in front of the player", []);

        return new Command(
            "spawn",
            "Puts a domain in the world at x y z, or a few metres in front of the player",
            (arguments, cancel) => SpawnAsync(arguments.Get(name), arguments.Get(where), cancel)
        )
        {
            Parameters = [name, where],
        };

        async Task<Result<JsonObject?>> SpawnAsync(string name, string[] where, CancellationToken cancel)
        {
            Result<AssetHandle<Domain>> found = CommandLookups.FindAsset<Domain>(assets, name);
            if (!found.Ok)
                return Result.Failure($"{name} was not spawned: {found.Error}");

            // With no place given, it goes in front of the player, the way it faces, or to the origin with no player.
            Vector3 ahead = Vector3.Zero;
            if (where.Length == 0 && world.Entities.FindPlayer() is { } player)
                ahead = player.Position + (Vector3.Transform(Vector3.UnitZ, player.Rotation) * SpawnAheadMeters);

            Result<Vector3> position =
                where.Length == 0 ? Result.Success(ahead) : CommandLookups.ParsePosition(where, NumberStyles.Float);
            if (!position.Ok)
                return Result.Failure($"{name} was not spawned: {position.Error}");

            Transform place = new() { Position = position.Value };
            Result<ImmutableArray<Entity>> spawned = await world
                .SpawnAsync(found.Value, place, null, cancel)
                .ConfigureAwait(false);
            if (!spawned.Ok)
                return Result.Failure($"{name} was not spawned: {spawned.Error}");

            return Result.Success<JsonObject?>(
                new JsonObject
                {
                    ["entities"] = new JsonArray([.. spawned.Value.Select(entity => JsonValue.Create(entity.Id))]),
                }
            );
        }
    }
}
