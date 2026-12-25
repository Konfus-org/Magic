using System.Collections.Immutable;
using System.CommandLine;
using System.Globalization;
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
    public static Command CreateCommand(World world, Assets assets, JsonDialect json, ITerminal terminal, Log log)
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
                SpawnAsync(
                    world,
                    assets,
                    json,
                    terminal,
                    parsed.GetRequiredValue(name),
                    parsed.GetRequiredValue(where),
                    log
                )
        );

        return command;
    }

    private static async Task SpawnAsync(
        World world,
        Assets assets,
        JsonDialect json,
        ITerminal terminal,
        string name,
        string[] where,
        Log log
    )
    {
        AssetHandle<Prefab> found = CommandLookups.FindAsset<Prefab>(assets, name);
        if (found == AssetHandle<Prefab>.None)
        {
            log.Error($"There is no prefab at or named {name}.");

            return;
        }

        // With no place given, it goes in front of the player, the way it faces, or to the origin with no player.
        Vector3 ahead = Vector3.Zero;
        if (where.Length == 0 && world.FindPlayer() is { } player)
            ahead = player.Position + (Vector3.Transform(Vector3.UnitZ, player.Rotation) * SpawnAheadMetres);

        Result<Vector3> position =
            where.Length == 0 ? Result.Success(ahead) : CommandLookups.ParsePosition(where, NumberStyles.Float);
        if (!position.Ok)
        {
            log.Error($"spawn {name}: {position.Error}");

            return;
        }

        Transform place = new() { Position = position.Value };
        Result<ImmutableArray<Entity>> spawned = await world
            .SpawnAsync(found, place, null, CancellationToken.None)
            .ConfigureAwait(false);
        if (!spawned.Ok)
        {
            log.Error($"{name} was not spawned: {spawned.Error}");

            return;
        }

        JsonObject made = new()
        {
            ["entities"] = new JsonArray([.. spawned.Value.Select(entity => JsonValue.Create(entity.Id))]),
        };
        terminal.WriteResult(made.ToJsonString(json.Options));
    }
}
