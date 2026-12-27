using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text.Json.Nodes;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Media;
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
        Parameter<string[]> place = new("place", "A position x y z, a domain, or a domain followed by x y z", []);

        return new Command(
            "go-to",
            "Goes to a position, domain, entity id or named place",
            (arguments, _) => GoToAsync(assets, world, threads, progress, arguments.Get(place))
        )
        {
            Parameters = [place],
        };
    }

    private static async Task<Result<JsonObject?>> GoToAsync(
        Assets assets,
        World world,
        Threads threads,
        IProgress<LoadProgress> progress,
        string[] place
    )
    {
        if (place.Length == 3)
        {
            Result<Vector3> position = CommandLookups.ParsePosition(place, NumberStyles.Float);
            if (!position.Ok)
                return Result.Failure($"go-to: {position.Error}");

            await threads.Enter(EngineThread.Game);

            return MovePlayer(world, position.Value, null);
        }

        // After a domain, a number can have a group separator, as 1,000.
        const NumberStyles Grouped = NumberStyles.Float | NumberStyles.AllowThousands;
        if (place.Length == 4 && CommandLookups.ParsePosition(place.AsSpan(1), Grouped) is { Ok: true } there)
        {
            AssetHandle<Domain> named = CommandLookups.FindAsset<Domain>(assets, place[0]);
            if (named == AssetHandle<Domain>.None)
                return Result.Failure($"The player was not moved: there is no domain named {place[0]}.");

            Result<JsonObject?> opened = await OpenDomainAsync(world, progress, named, place[0]).ConfigureAwait(false);
            if (!opened.Ok)
                return opened;

            await threads.Enter(EngineThread.Game);

            return MovePlayer(world, there.Value, null);
        }

        if (place.Length != 1)
            return Result.Failure("go-to takes x y z, a domain name or id, or a domain followed by x y z.");

        string asked = place[0];
        AssetHandle<Domain> domain = CommandLookups.FindAsset<Domain>(assets, asked);
        if (domain != AssetHandle<Domain>.None)
            return await OpenDomainAsync(world, progress, domain, asked).ConfigureAwait(false);

        // An entity by its id, else by the name of its part.
        ImmutableArray<DomainQuery.Spawned> spawned = DomainQuery.ReadWorld(world);
        DomainQuery.Spawned? found = int.TryParse(asked, CultureInfo.InvariantCulture, out int id)
            ? spawned.FirstOrDefault(item => item.Id == id)
            : null;
        found ??= spawned.FirstOrDefault(item =>
            item.Placed is { Part.Name: { Length: > 0 } name } && name.Equals(asked, StringComparison.OrdinalIgnoreCase)
        );
        if (found is null)
            return Result.Failure($"There is no domain, entity or place named {asked}.");

        await threads.Enter(EngineThread.Game);
        Transform at = found.Components.OfType<Transform>().FirstOrDefault();

        return MovePlayer(world, at.Position, at.Rotation);
    }

    private static async Task<Result<JsonObject?>> OpenDomainAsync(
        World world,
        IProgress<LoadProgress> progress,
        AssetHandle<Domain> domain,
        string name
    )
    {
        Result opened = await world.OpenAsync(domain, progress, CancellationToken.None).ConfigureAwait(false);

        return opened.Ok ? Command.Done : Result.Failure($"{name} did not open: {opened.Error}");
    }

    // Puts each entity tagged player at position, and turns it when a rotation is given. Game thread.
    private static Result<JsonObject?> MovePlayer(World world, Vector3 position, Quaternion? rotation)
    {
        if (!float.IsFinite(position.X + position.Y + position.Z))
            return Result.Failure("The player was not moved: the position is not a finite number.");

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

        return isMoved
            ? Command.Done
            : Result.Failure(
                $"The player was not moved: {EntityPaths.FindComponents(world, "player.transform").Error}"
            );
    }
}
