using System.Collections.Immutable;
using System.CommandLine;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Magic.Debugging;
using Magic.Ecs.Components;
using Magic.Media;
using Magic.Threading;
using Magic.Utils;
using Magic.Worlds;

namespace Magic.CommandLine.Commands;

/// <summary>
/// <c>go-to</c>: moves the player to a position or named place, or opens a domain and moves there.
/// </summary>
internal sealed class GoToCommand(App app, Assets assets, World world, Threads threads)
{
    public async Task GoToAsync(IProgress<LoadProgress> progress, string[] place)
    {
        if (!CommandLookups.IsProjectOpen(app, "go to in"))
            return;

        if (place.Length == 3)
        {
            Result<Vector3> position = CommandLookups.ParsePosition(place);
            if (!position.Ok)
            {
                Log.Error($"go-to: {position.Error}");
                return;
            }

            await threads.Enter(EngineThread.Game);
            MovePlayer(position.Value);

            return;
        }

        if (
            place.Length == 4
            && float.TryParse(place[1], CultureInfo.InvariantCulture, out float x)
            && float.TryParse(place[2], CultureInfo.InvariantCulture, out float y)
            && float.TryParse(place[3], CultureInfo.InvariantCulture, out float z)
        )
        {
            await OpenDomainAsync(place[0], progress).ConfigureAwait(false);
            await threads.Enter(EngineThread.Game);
            MovePlayer(new Vector3(x, y, z));

            return;
        }

        if (place.Length == 1)
        {
            if (await OpenDomainAsync(place[0], progress).ConfigureAwait(false))
                return;

            await GoToEntityAsync(place[0]).ConfigureAwait(false);

            return;
        }

        Log.Error("go-to takes x y z, a domain name or id, or a domain followed by x y z.");
    }

    /// <summary>
    /// <c>go-to</c>, which runs <see cref="GoToAsync"/>.
    /// </summary>
    internal Command Create(IProgress<LoadProgress> progress)
    {
        Argument<string[]> place = new("place")
        {
            Description = "A position x y z, a domain, or a domain followed by x y z",
            Arity = ArgumentArity.ZeroOrMore,
            DefaultValueFactory = _ => [],
        };
        Command command = new("go-to", "Goes to a position, domain, entity id or named place") { place };
        command.SetAction((parsed, cancel) => GoToAsync(progress, parsed.GetRequiredValue(place)));

        return command;
    }

    private static string ToJson(Vector3 value) =>
        string.Create(CultureInfo.InvariantCulture, $"{{\"x\":{value.X},\"y\":{value.Y},\"z\":{value.Z}}}");

    private static string ToJson(Quaternion value) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"{{\"x\":{value.X},\"y\":{value.Y},\"z\":{value.Z},\"w\":{value.W}}}"
        );

    private async Task<bool> OpenDomainAsync(string name, IProgress<LoadProgress> progress)
    {
        AssetHandle<Domain> domain = CommandLookups.FindAsset<Domain>(assets, name);
        if (domain == AssetHandle<Domain>.None)
            return false;

        Result opened = await world.OpenAsync(domain, progress, CancellationToken.None).ConfigureAwait(false);
        if (!opened.Ok)
            Log.Error($"{name} did not open: {opened.Error}");

        return true;
    }

    private async Task GoToEntityAsync(string asked)
    {
        ImmutableArray<DomainQuery.Spawned> spawned = DomainQuery.ReadWorld(world);
        if (int.TryParse(asked, CultureInfo.InvariantCulture, out int id))
        {
            DomainQuery.Spawned? entity = spawned.FirstOrDefault(item => item.Id == id);
            if (entity is not null)
            {
                await threads.Enter(EngineThread.Game);
                MovePlayer(entity.Components.OfType<Transform>().FirstOrDefault());

                return;
            }
        }

        ImmutableDictionary<ulong, ImmutableArray<PlacedPart>> prefabs = await DomainQuery
            .ReadPrefabsAsync(app, assets, world, spawned)
            .ConfigureAwait(false);
        foreach (DomainQuery.Spawned entity in spawned)
        {
            if (
                DomainQuery.FindPart(prefabs, entity) is not { } part
                || part.Part.Name is not { Length: > 0 } name
                || !name.Equals(asked, StringComparison.OrdinalIgnoreCase)
            )
                continue;

            await threads.Enter(EngineThread.Game);
            MovePlayer(entity.Components.OfType<Transform>().FirstOrDefault());

            return;
        }

        Log.Error($"There is no domain, entity or place named {asked}.");
    }

    private void MovePlayer(Vector3 position)
    {
        Result<int> placed = EntityPaths.Write(world, "player.transform.position", [ToJson(position)]);
        if (!placed.Ok)
            Log.Error($"The player was not moved: {placed.Error}");
    }

    private void MovePlayer(Transform at)
    {
        Result<int> placed = EntityPaths.Write(world, "player.transform.position", [ToJson(at.Position)]);
        Result<int> turned = placed.Ok
            ? EntityPaths.Write(world, "player.transform.rotation", [ToJson(at.Rotation)])
            : placed;
        if (!turned.Ok)
            Log.Error($"The player was not moved: {turned.Error}");
    }
}
