using Magic.Ecs;
using Magic.Media;

namespace Magic.Resources.Components;

/// <summary>
/// The domain whose files made an entity: the domain, the prefab, and how many entities that prefab made before it.
/// </summary>
/// <remarks>
/// It is the same in each run, so a save finds what changed in each entity that the files of a domain make. An entity
/// made while the game runs has no owner.
/// </remarks>
public record struct Owner : IComponent
{
    public AssetHandle<Domain> Domain;

    public AssetHandle<Prefab> Prefab;

    /// <summary>
    /// How many entities the prefab made in the domain before this one.
    /// </summary>
    public int Index;
}
