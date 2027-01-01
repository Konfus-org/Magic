using System.Collections.Immutable;
using System.Numerics;
using Magic.Ecs;
using Magic.Media;

namespace Magic.Worlds;

/// <summary>
/// One load of a domain into the world: which domain, where, and the entities that it made.
/// </summary>
/// <remarks>
/// One domain at two positions is two of these. <see cref="World.Unload"/> takes it.
/// </remarks>
public sealed class LoadedDomain
{
    internal LoadedDomain(AssetHandle<Domain> asset, Vector3 position, ImmutableArray<DomainPart> parts)
    {
        Asset = asset;
        Position = position;
        Parts = parts;
    }

    public AssetHandle<Domain> Asset { get; }

    /// <summary>
    /// Where the positions of the file start.
    /// </summary>
    public Vector3 Position { get; }

    /// <summary>
    /// The entity of each part of the file, in the order of <see cref="Placement.PlaceParts"/>. The game can have
    /// destroyed one, and no entity is here after the unload.
    /// </summary>
    public ImmutableArray<Entity> Entities { get; internal set; } = [];

    /// <summary>
    /// The parts of the file as the entities were made from them.
    /// </summary>
    public ImmutableArray<DomainPart> Parts { get; internal set; }
}
