using System.Collections.Immutable;
using Magic.Ecs;
using Magic.Resources.Components;

namespace Magic.Media;

/// <summary>
/// A bundle of entities, spawned together wherever it is put: a tree of parts, each one entity.
/// </summary>
/// <remarks>
/// A prefab that it places is a part whose children are that prefab's parts. Positions are relative to where it is put.
/// A gem reads its files.
/// </remarks>
public sealed class Prefab : IAsset<Prefab>
{
    public required ImmutableArray<PrefabPart> Parts { get; init; }
}

/// <summary>
/// One part of a prefab and where it goes in the world (<see cref="Worlds.Placement.PlaceParts"/>).
/// </summary>
public readonly record struct PlacedPart(PrefabPart Part, Transform At);

/// <summary>
/// One part of a <see cref="Prefab"/>, spawned as one entity: its components, its tags among them, and the parts under
/// it, whose transforms are relative to its own.
/// </summary>
public sealed class PrefabPart
{
    /// <summary>
    /// What messages call it.
    /// </summary>
    public string Name { get; init; } = string.Empty;

    public ImmutableArray<IComponent> Components { get; init; } = [];

    /// <summary>
    /// The prefab that the part places, whose parts are the first of <see cref="Children"/>; none when it places
    /// none.
    /// </summary>
    public AssetHandle<Prefab> Placed { get; init; }

    public ImmutableArray<PrefabPart> Children { get; init; } = [];
}
