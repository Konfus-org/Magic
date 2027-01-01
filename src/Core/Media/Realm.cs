using System.Collections.Immutable;
using System.Numerics;

namespace Magic.Media;

/// <summary>
/// One world, such as a level or a planet: the list of its domains, and where each one goes.
/// </summary>
/// <remarks>
/// <see cref="Worlds.World.OpenAsync"/> opens it. Its file is this class as JSON, such as
/// <c>{ "domains": [ { "domain": { "id": 7 } } ] }</c>.
/// </remarks>
public sealed class Realm : IAsset<Realm>
{
    public ImmutableArray<RealmDomain> Domains { get; init; } = [];
}

/// <summary>
/// One domain of a <see cref="Realm"/>.
/// </summary>
/// <remarks>
/// With no bounds, the domain is loaded at the origin while the realm is open, as the sky and the player are. With
/// bounds, the <see cref="Worlds.IWorldStreaming"/> of the run decides when it is loaded, and the positions of its
/// file start at <see cref="Bounds.Min"/>. One domain can be in a realm at more than one place.
/// </remarks>
public record struct RealmDomain
{
    public AssetHandle<Domain> Domain;

    public Bounds? Bounds;
}

/// <summary>
/// A box in the world, in metres, with its sides along the axes.
/// </summary>
public record struct Bounds
{
    /// <summary>
    /// The corner with the lowest numbers.
    /// </summary>
    public Vector3 Min;

    /// <summary>
    /// The corner with the highest numbers.
    /// </summary>
    public Vector3 Max;
}
