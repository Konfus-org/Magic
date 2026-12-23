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
internal sealed class SpawnCommand(App app, World world, Assets assets, ITerminal terminal)
{
    /// <summary>
    /// How far in front of the player a prefab spawned without a place goes.
    /// </summary>
    private const float SpawnAheadMetres = 3;

    public async Task SpawnAsync(string name, string[] where)
    {
        if (!CommandLookups.IsProjectOpen(app, $"spawn {name} in"))
            return;

        AssetHandle<Prefab> found = CommandLookups.FindAsset<Prefab>(assets, name);
        if (found == AssetHandle<Prefab>.None)
        {
            Log.Error($"There is no prefab at or named {name}.");

            return;
        }

        Result<Vector3> position =
            where.Length == 0 ? Result.Success(GetAheadOfPlayer()) : CommandLookups.ParsePosition(where);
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

    /// <summary>
    /// <c>spawn</c>, which runs <see cref="SpawnAsync"/>.
    /// </summary>
    internal Command Create()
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
            (parsed, cancel) => SpawnAsync(parsed.GetRequiredValue(name), parsed.GetRequiredValue(where))
        );

        return command;
    }

    // SpawnAheadMetres in front of the player, the way it faces; the origin when there is no player.
    private Vector3 GetAheadOfPlayer() =>
        CommandLookups.FindPlayer(world) is { } player
            ? player.Position + (Vector3.Transform(Vector3.UnitZ, player.Rotation) * SpawnAheadMetres)
            : Vector3.Zero;
}
