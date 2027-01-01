using System.Collections.Immutable;
using System.Linq;
using System.Numerics;
using Magic.Ecs;
using Magic.Media;
using Magic.Resources.Components;

namespace Magic.Worlds;

// A prefab a domain places, where, and the prefab as it was read.
internal readonly record struct PlacedPrefab(AssetHandle<Prefab> Handle, Transform At, Prefab Prefab);

// A domain, as it was read, and the prefabs it places.
internal readonly record struct DomainRead(
    AssetHandle<Domain> Handle,
    Domain Domain,
    ImmutableArray<PlacedPrefab> Prefabs
);

// What the files of a domain or of a spawned prefab make: where each part goes, the components of its entity, and the
// key of that entity, which is the same in each run. Nothing here reads the world, so each call is safe on any thread.
internal static class Placement
{
    // Each part that the domain places, with the owner of its entity. The index of an owner counts the parts of one
    // prefab through each place of it, so a prefab that the domain places two times gives each part its own owner.
    public static IEnumerable<(Owner Owner, PlacedPart Part)> GetPlaced(DomainRead domain)
    {
        Dictionary<AssetHandle<Prefab>, int> counts = [];
        foreach (PlacedPrefab prefab in domain.Prefabs)
        {
            foreach (PlacedPart part in PlaceParts(prefab.Prefab, prefab.At))
            {
                int index = counts.GetValueOrDefault(prefab.Handle);
                counts[prefab.Handle] = index + 1;

                yield return (
                    new Owner
                    {
                        Domain = domain.Handle,
                        Prefab = prefab.Handle,
                        Index = index,
                    },
                    part
                );
            }
        }
    }

    // The entities of the prefabs of the domain, each with its owner.
    public static ImmutableArray<ImmutableArray<IComponent>> GetEntities(DomainRead domain) =>
        [.. GetPlaced(domain).Select(static placed => ToComponents(placed.Part).Add(placed.Owner))];

    // One entity for each part of the prefab of the spawn, as PlaceParts orders and places them, each with its part.
    public static ImmutableArray<ImmutableArray<IComponent>> GetEntities(Prefab prefab, SpawnedPart spawn) =>
        [.. PlaceParts(prefab, spawn.At).Select((part, index) => ToComponents(part).Add(spawn with { Index = index }))];

    // The entities that the files of the domains and of the spawned prefabs make, by their keys.
    public static Dictionary<string, IReadOnlyDictionary<Type, IComponent>> GetEntitiesByKey(
        ImmutableArray<DomainRead> domains,
        ImmutableArray<(SpawnedPart Spawn, Prefab Prefab)> spawns
    )
    {
        ImmutableArray<IComponent>[] entities =
        [
            .. domains.SelectMany(domain => GetEntities(domain)),
            .. spawns.SelectMany(static spawned => GetEntities(spawned.Prefab, spawned.Spawn)),
        ];
        KeyValuePair<string, IReadOnlyDictionary<Type, IComponent>>[] placed = new KeyValuePair<
            string,
            IReadOnlyDictionary<Type, IComponent>
        >[entities.Length];

        // GetEntities puts the owner or the spawned part of each entity last.
        Parallel.For(
            0,
            entities.Length,
            i => placed[i] = new(GetKey(entities[i][^1]), WorldChanges.ToByType(entities[i]))
        );

        return [with(placed)];
    }

    // The key of a placed or a spawned entity by its Owner or its SpawnedPart, the same in each run.
    public static string GetKey(IComponent source) => source is SpawnedPart part ? GetKey(part) : GetKey((Owner)source);

    public static string GetKey(Owner owner) => $"{owner.Domain.Id}/{owner.Prefab.Id}/{owner.Index}";

    public static string GetKey(SpawnedPart part) => $"spawn/{part.Spawn}/{part.Index}";

    // Where the domain places each of its prefabs: its globals first, then its chunks.
    public static ImmutableArray<(AssetHandle<Prefab> Prefab, Transform At)> GetPlaces(Domain domain) =>
        [
            .. domain.Globals.Select(static global => (global, new Transform())),
            .. domain.Chunks.Select(chunk =>
                (chunk.Prefab, new Transform { Position = new Vector3(chunk.X, chunk.Y, chunk.Z) * domain.ChunkSize })
            ),
        ];

    // Each part of the prefab put at the transform at, with its transform in the world: a part before the parts under
    // it. It is the order in which the world spawns the parts, so a part's place in the list is the Owner.Index of the
    // entity that it spawns as.
    public static ImmutableArray<PlacedPart> PlaceParts(Prefab prefab, Transform at)
    {
        ImmutableArray<PlacedPart>.Builder placed = ImmutableArray.CreateBuilder<PlacedPart>();
        AddPlaced(prefab.Parts, at, placed);

        return placed.ToImmutable();
    }

    private static void AddPlaced(
        ImmutableArray<PrefabPart> parts,
        Transform parent,
        ImmutableArray<PlacedPart>.Builder placed
    )
    {
        foreach (PrefabPart part in parts)
        {
            // The part's transform under its parent's, or its parent's place when the part has none.
            Transform? own = part.Components.OfType<Transform>().Cast<Transform?>().FirstOrDefault();
            Transform at = own is { } local ? local.Under(parent) : parent;
            placed.Add(new PlacedPart(part, at));
            AddPlaced(part.Children, at, placed);
        }
    }

    // The components of the entity of a placed part: those of the part, with its transform where it is placed.
    private static ImmutableArray<IComponent> ToComponents(PlacedPart placed) =>
        ImmutableArray.CreateRange(
            placed.Part.Components,
            static (component, at) => component is Transform ? at : component,
            placed.At
        );
}
