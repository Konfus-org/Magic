using Magic.Ecs;
using Magic.Media;

namespace Magic.WorldStreaming.Resources.Components;

/// <summary>
/// A place where a domain loads when the player comes near, on an entity that also has a transform.
/// </summary>
/// <remarks>
/// The place is a cube. The transform has its corner with the lowest numbers, which is also where the positions of
/// the domain start. Put the chunks in a domain that the game loads: when it unloads, the domains of its chunks
/// unload too. A change of the entities of a chunk is lost when the chunk unloads.
/// </remarks>
public record struct Chunk : IComponent
{
    public AssetHandle<Domain> Domain;

    /// <summary>
    /// The length of each side of the cube, in metres.
    /// </summary>
    public float Size;

    /// <summary>
    /// How near the player comes to the cube before the domain loads, in metres.
    /// </summary>
    public float Distance;
}
