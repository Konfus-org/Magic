using Magic.Media;

namespace Magic.Ecs.Components;

/// <summary>
/// The domain whose files made an entity: the domain, the prefab, and how many entities that prefab made before it.
/// </summary>
/// <remarks>
/// It is the same in each run, so a save finds what changed in each entity that the files of a domain make. An entity
/// made while the game runs has no owner.
/// </remarks>
public record struct Owner(AssetHandle<Domain> Domain, AssetHandle<Prefab> Prefab, int Index) : IComponent
{
    public readonly void AddHandles(ISet<ulong> ids)
    {
        Domain.AddTo(ids);
        Prefab.AddTo(ids);
    }
}
