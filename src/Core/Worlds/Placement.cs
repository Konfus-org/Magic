using System.Collections.Immutable;
using System.Linq;
using Magic.Ecs;
using Magic.Media;
using Magic.Resources.Components;

namespace Magic.Worlds;

/// <summary>
/// What the parts of a domain or of a prefab make when they are put at a place.
/// </summary>
public static class Placement
{
    /// <summary>
    /// Each part put at <paramref name="at"/>, with its transform in the world: a part before the parts under it.
    /// </summary>
    /// <remarks>
    /// It is the order in which the world makes the entities, so the place of a part in the list is the place of its
    /// entity in <see cref="LoadedDomain.Entities"/>.
    /// </remarks>
    public static ImmutableArray<PlacedPart> PlaceParts(ImmutableArray<PrefabPart> parts, Transform at)
    {
        ImmutableArray<PlacedPart>.Builder placed = ImmutableArray.CreateBuilder<PlacedPart>();
        AddPlaced(parts, at, placed);

        return placed.ToImmutable();
    }

    /// <summary>
    /// The components of one entity for each part, as <see cref="PlaceParts"/> orders and places them.
    /// </summary>
    public static ImmutableArray<ImmutableArray<IComponent>> GetEntities(
        ImmutableArray<PrefabPart> parts,
        Transform at
    ) => [.. PlaceParts(parts, at).Select(ToComponents)];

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

    // The components of the part, with its transform where it is placed.
    private static ImmutableArray<IComponent> ToComponents(PlacedPart placed) =>
        ImmutableArray.CreateRange(
            placed.Part.Components,
            static (component, at) => component is Transform ? at : component,
            placed.At
        );
}
