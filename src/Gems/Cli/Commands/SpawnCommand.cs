using System.Collections.Immutable;
using System.CommandLine;
using System.Linq;
using System.Numerics;
using System.Text.Json.Nodes;
using Magic.Debugging;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Files;
using Magic.Media;
using Magic.Utils;
using Magic.Worlds;

namespace Magic.CommandLine.Commands;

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
    public static Command Create(World world, Assets assets, ITerminal terminal)
    {
        Argument<string> name = new("prefab") { Description = "The prefab's path or name" };
        Argument<string[]> where = new("at")
        {
            Description = "x y z; none for in front of the player",
            Arity = ArgumentArity.ZeroOrMore,
            DefaultValueFactory = _ => [],
        };
        Command command = new("spawn", "Puts a prefab in the world at x y z, or a few metres in front of the player")
        {
            name,
            where,
        };
        command.SetAction(
            (parsed, cancel) =>
                SpawnAsync(world, assets, terminal, parsed.GetRequiredValue(name), parsed.GetRequiredValue(where))
        );

        return command;
    }

    private static async Task SpawnAsync(World world, Assets assets, ITerminal terminal, string name, string[] where)
    {
        AssetHandle<Prefab> found = CommandLookups.FindAsset<Prefab>(assets, name);
        if (found == AssetHandle<Prefab>.None)
        {
            Log.Error($"There is no prefab at or named {name}.");

            return;
        }

        Result<Vector3> position =
            where.Length == 0 ? Result.Success(GetAheadOfPlayer(world)) : CommandLookups.ParsePosition(where);
        if (!position.Ok)
        {
            Log.Error($"spawn {name}: {position.Error}");

            return;
        }

        Transform place = new() { Position = position.Value };
        Result<ImmutableArray<Entity>> spawned = await world
            .SpawnAsync(found, place, null, CancellationToken.None)
            .ConfigureAwait(false);
        if (!spawned.Ok)
        {
            Log.Error($"{name} was not spawned: {spawned.Error}");

            return;
        }

        JsonObject made = new()
        {
            ["entities"] = new JsonArray([.. spawned.Value.Select(entity => JsonValue.Create(entity.Id))]),
        };
        terminal.WriteResult(made.ToJsonString(Json.Options));
    }

    // SpawnAheadMetres in front of the player, the way it faces; the origin when there is no player.
    private static Vector3 GetAheadOfPlayer(World world) =>
        CommandLookups.FindPlayer(world) is { } player
            ? player.Position + (Vector3.Transform(Vector3.UnitZ, player.Rotation) * SpawnAheadMetres)
            : Vector3.Zero;
}
