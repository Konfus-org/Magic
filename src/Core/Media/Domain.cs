using System.Collections.Immutable;
using Magic.Ecs;
using Magic.Resources.Components;

namespace Magic.Media;

/// <summary>
/// A bundle of entities that is put in the world as one, such as a tree, a house or a level: a tree of parts, each
/// one entity.
/// </summary>
/// <remarks>
/// <para>
/// The world loads it at a place and unloads it as one (<see cref="Worlds.World.LoadAsync"/>), or spawns a copy of it
/// whose entities the caller owns (<see cref="Worlds.World.SpawnAsync"/>). A position in its file starts at the place
/// where it is put.
/// </para>
/// <para>
/// A domain that it places is a part whose children are the parts of that domain. A gem reads its files.
/// </para>
/// </remarks>
public sealed class Domain : IAsset<Domain>
{
    public required ImmutableArray<DomainPart> Parts { get; init; }
}

/// <summary>
/// One part of a domain and where it goes in the world (<see cref="Worlds.Placement.PlaceParts"/>).
/// </summary>
public readonly record struct PlacedPart(DomainPart Part, Transform At);

/// <summary>
/// One part of a <see cref="Domain"/>, spawned as one entity: its components, its tags among them, and the parts under
/// it, whose transforms are relative to its own.
/// </summary>
public sealed class DomainPart
{
    /// <summary>
    /// What messages call it.
    /// </summary>
    public string Name { get; init; } = string.Empty;

    public ImmutableArray<IComponent> Components { get; init; } = [];

    /// <summary>
    /// The domain that the part places, whose parts are the first of <see cref="Children"/>; none when it places
    /// none.
    /// </summary>
    public AssetHandle<Domain> Placed { get; init; }

    public ImmutableArray<DomainPart> Children { get; init; } = [];
}
