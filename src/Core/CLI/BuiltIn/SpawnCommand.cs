using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text.Json.Nodes;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Media;
using Magic.Utils;
using Magic.Worlds;

namespace Magic.CLI.BuiltIn;

/// <summary>
/// <c>spawn</c>: puts a prefab, by its path or name, in the world at x y z, or a few metres in front of the player.
/// </summary>
/// <remarks>
/// It holds <c>wait loaded</c> while the prefab comes, and prints the ids of the entities that it made as JSON.
/// </remarks>
internal static class SpawnCommand
{
    // How far in front of the player a prefab spawned without a place goes.
    private const float SpawnAheadMetres = 3;

    /// <summary>
    /// <c>spawn</c>, which runs <see cref="SpawnAsync"/>.
    /// </summary>
    public static Command CreateCommand(World world, Assets assets)
    {
        Parameter<string> name = new("prefab", "The prefab's path or name");
        Parameter<string[]> where = new("at", "x y z; none for in front of the player", []);

        return new Command(
            "spawn",
            "Puts a prefab in the world at x y z, or a few metres in front of the player",
            (arguments, _) => SpawnAsync(world, assets, arguments.Get(name), arguments.Get(where))
        )
        {
            Parameters = [name, where],
        };
    }

    private static async Task<Result<JsonObject?>> SpawnAsync(World world, Assets assets, string name, string[] where)
    {
        AssetHandle<Prefab> found = CommandLookups.FindAsset<Prefab>(assets, name);
        if (found == AssetHandle<Prefab>.None)
            return Result.Failure($"There is no prefab at or named {name}.");

        // With no place given, it goes in front of the player, the way it faces, or to the origin with no player.
        Vector3 ahead = Vector3.Zero;
        if (where.Length == 0 && world.FindPlayer() is { } player)
            ahead = player.Position + (Vector3.Transform(Vector3.UnitZ, player.Rotation) * SpawnAheadMetres);

        Result<Vector3> position =
            where.Length == 0 ? Result.Success(ahead) : CommandLookups.ParsePosition(where, NumberStyles.Float);
        if (!position.Ok)
            return Result.Failure($"spawn {name}: {position.Error}");

        Transform place = new() { Position = position.Value };
        Result<ImmutableArray<Entity>> spawned = await world
            .SpawnAsync(found, place, null, CancellationToken.None)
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
