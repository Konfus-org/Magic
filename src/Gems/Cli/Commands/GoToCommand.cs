using System.Collections.Immutable;
using System.CommandLine;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Magic.Debugging;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Media;
using Magic.Threading;
using Magic.Utils;
using Magic.Worlds;

namespace Magic.CommandLine.Commands;

/// <summary>
/// <c>go-to</c>: moves the player to a position or named place, or opens a domain and moves there.
/// </summary>
internal static class GoToCommand
{
    public static Command CreateCommand(
        Assets assets,
        World world,
        Threads threads,
        IProgress<LoadProgress> progress,
        Log log
    )
    {
        Argument<string[]> place = new("place")
        {
            Description = "A position x y z, a domain, or a domain followed by x y z",
            Arity = ArgumentArity.ZeroOrMore,
            DefaultValueFactory = _ => [],
        };
        Command command = new("go-to", "Goes to a position, domain, entity id or named place") { place };
        command.SetAction(
            (parsed, cancel) => GoToAsync(assets, world, threads, progress, parsed.GetRequiredValue(place), log)
        );

        return command;
    }

    private static async Task GoToAsync(
        Assets assets,
        World world,
        Threads threads,
        IProgress<LoadProgress> progress,
        string[] place,
        Log log
    )
    {
        if (place.Length == 3)
        {
            Result<Vector3> position = CommandLookups.ParsePosition(place, NumberStyles.Float);
            if (!position.Ok)
            {
                log.Error($"go-to: {position.Error}");

                return;
            }

            await threads.Enter(EngineThread.Game);
            MovePlayer(world, position.Value, null, log);

            return;
        }

        // After a domain, a number can have a group separator, as 1,000.
        const NumberStyles Grouped = NumberStyles.Float | NumberStyles.AllowThousands;
        if (place.Length == 4 && CommandLookups.ParsePosition(place.AsSpan(1), Grouped) is { Ok: true } there)
        {
            AssetHandle<Domain> named = CommandLookups.FindAsset<Domain>(assets, place[0]);
            if (named == AssetHandle<Domain>.None)
            {
                log.Error($"The player was not moved: there is no domain named {place[0]}.");

                return;
            }

            if (!await OpenDomainAsync(world, progress, named, place[0], log).ConfigureAwait(false))
                return;

            await threads.Enter(EngineThread.Game);
            MovePlayer(world, there.Value, null, log);

            return;
        }

        if (place.Length != 1)
        {
            log.Error("go-to takes x y z, a domain name or id, or a domain followed by x y z.");

            return;
        }

        string asked = place[0];
        AssetHandle<Domain> domain = CommandLookups.FindAsset<Domain>(assets, asked);
        if (domain != AssetHandle<Domain>.None)
        {
            await OpenDomainAsync(world, progress, domain, asked, log).ConfigureAwait(false);

            return;
        }

        // An entity by its id, else by the name of its part.
        ImmutableArray<DomainQuery.Spawned> spawned = DomainQuery.ReadWorld(world);
        DomainQuery.Spawned? found = int.TryParse(asked, CultureInfo.InvariantCulture, out int id)
            ? spawned.FirstOrDefault(item => item.Id == id)
            : null;
        found ??= spawned.FirstOrDefault(item =>
            item.Placed is { Part.Name: { Length: > 0 } name } && name.Equals(asked, StringComparison.OrdinalIgnoreCase)
        );
        if (found is null)
        {
            log.Error($"There is no domain, entity or place named {asked}.");

            return;
        }

        await threads.Enter(EngineThread.Game);
        Transform at = found.Components.OfType<Transform>().FirstOrDefault();
        MovePlayer(world, at.Position, at.Rotation, log);
    }

    // Whether the domain opened. When it did not, the error is in the log.
    private static async Task<bool> OpenDomainAsync(
        World world,
        IProgress<LoadProgress> progress,
        AssetHandle<Domain> domain,
        string name,
        Log log
    )
    {
        Result opened = await world.OpenAsync(domain, progress, CancellationToken.None).ConfigureAwait(false);
        if (!opened.Ok)
            log.Error($"{name} did not open: {opened.Error}");

        return opened.Ok;
    }

    // Puts each entity tagged player at position, and turns it when a rotation is given. Game thread.
    private static void MovePlayer(World world, Vector3 position, Quaternion? rotation, Log log)
    {
        if (!float.IsFinite(position.X + position.Y + position.Z))
        {
            log.Error("The player was not moved: the position is not a finite number.");

            return;
        }

        bool isMoved = false;
        foreach (EcsChunk<Tags, Transform> chunk in world.Query<Tags, Transform>())
        {
            for (int i = 0; i < chunk.Entities.Length; i++)
            {
                if (!chunk.First[i].Has(Tag.Player))
                    continue;

                ref Transform transform = ref world.Mutate<Transform>(chunk.Entities[i]);
                transform.Position = position;
                transform.Rotation = rotation ?? transform.Rotation;
                isMoved = true;
            }
        }

        if (!isMoved)
            log.Error($"The player was not moved: {EntityPaths.FindComponents(world, "player.transform").Error}");
    }
}
