using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text.Json.Nodes;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Media;
using Magic.Resources.Components;
using Magic.Threading;
using Magic.Utils;
using Magic.Worlds;

namespace Magic.CLI.BuiltIn;

/// <summary>
/// <c>go-to</c>: moves the player to a position or named place, or opens a domain and moves there.
/// </summary>
internal static class GoToCommand
{
    public static Command CreateCommand(Assets assets, World world, Threads threads, IProgress<LoadProgress> progress)
    {
        Parameter<string[]> place = new(
            "place",
            "A position x y z; the path, the id or the name of a domain, and then x y z in it when wanted; an entity id; or the name of a place",
            []
        );

        return new Command(
            "go-to",
            "Goes to a position, domain, entity id or named place",
            (arguments, cancel) => GoToAsync(arguments.Get(place), cancel)
        )
        {
            Parameters = [place],
        };

        async Task<Result<JsonObject?>> GoToAsync(string[] place, CancellationToken cancel)
        {
            if (place.Length == 3)
            {
                Result<Vector3> position = CommandLookups.ParsePosition(place, NumberStyles.Float);
                if (!position.Ok)
                    return Result.Failure($"The player was not moved: {position.Error}");

                await threads.Enter(EngineThread.Game);

                return MovePlayer(world, position.Value, null);
            }

            // After a domain, a number can have a group separator, as 1,000.
            const NumberStyles Grouped = NumberStyles.Float | NumberStyles.AllowThousands;
            if (place.Length == 4 && CommandLookups.ParsePosition(place.AsSpan(1), Grouped) is { Ok: true } there)
            {
                Result<AssetHandle<Domain>> named = CommandLookups.FindAsset<Domain>(assets, place[0]);
                if (!named.Ok)
                    return Result.Failure($"The player was not moved: {named.Error}");

                Result<JsonObject?> opened = await OpenDomainAsync(world, progress, named.Value, place[0], cancel)
                    .ConfigureAwait(false);
                if (!opened.Ok)
                    return opened;

                await threads.Enter(EngineThread.Game);

                return MovePlayer(world, there.Value, null);
            }

            if (place.Length != 1)
                return Result.Failure(
                    "go-to takes x y z, a domain, a domain followed by x y z, an entity id or the name of a place."
                );

            string asked = place[0];
            bool isNumber = int.TryParse(asked, CultureInfo.InvariantCulture, out int id);

            // A number is the id of an entity first, so a domain with that id does not take its place.
            ImmutableArray<DomainQuery.Spawned> spawned = DomainQuery.ReadWorld(world);
            DomainQuery.Spawned? found = isNumber ? spawned.FirstOrDefault(item => item.Id == id) : null;
            if (found is null && CommandLookups.FindAsset<Domain>(assets, asked) is { Ok: true } domain)
                return await OpenDomainAsync(world, progress, domain.Value, asked, cancel).ConfigureAwait(false);

            // Else an entity by the name of its part.
            found ??= spawned.FirstOrDefault(item =>
                item.Placed is { Part.Name: { Length: > 0 } name }
                && name.Equals(asked, StringComparison.OrdinalIgnoreCase)
            );
            if (found is null)
                return Result.Failure($"The player was not moved: there is no domain, entity or place named {asked}.");

            await threads.Enter(EngineThread.Game);
            Transform at = found.Components.OfType<Transform>().FirstOrDefault();

            return MovePlayer(world, at.Position, at.Rotation);
        }
    }

    private static async Task<Result<JsonObject?>> OpenDomainAsync(
        World world,
        IProgress<LoadProgress> progress,
        AssetHandle<Domain> domain,
        string name,
        CancellationToken cancel
    )
    {
        Result<LoadedDomain> opened = await world.OpenAsync(domain, progress, cancel).ConfigureAwait(false);

        return opened.Ok ? Command.Done : Result.Failure($"{name} did not open: {opened.Error}");
    }

    // Puts each entity tagged player at position, and turns it when a rotation is given. Game thread.
    private static Result<JsonObject?> MovePlayer(World world, Vector3 position, Quaternion? rotation)
    {
        if (!float.IsFinite(position.X + position.Y + position.Z))
            return Result.Failure("The player was not moved: the position is not a finite number.");

        bool isMoved = false;
        foreach (EcsChunk<Tags, Transform> chunk in world.Entities.Query<Tags, Transform>())
        {
            for (int i = 0; i < chunk.Entities.Length; i++)
            {
                if (!chunk.First[i].Has(Tag.Player))
                    continue;

                ref Transform transform = ref world.Entities.Mutate<Transform>(chunk.Entities[i]);
                transform.Position = position;
                transform.Rotation = rotation ?? transform.Rotation;
                isMoved = true;
            }
        }

        return isMoved
            ? Command.Done
            : Result.Failure(
                $"The player was not moved: {EntityPaths.FindComponents(world.Entities, "player.transform").Error}"
            );
    }
}
