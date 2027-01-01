using Magic.Ecs;
using Magic.Media;

namespace Magic.Resources.Components;

/// <summary>
/// The prefab that the game spawned an entity from, where, and which of its parts the entity is.
/// </summary>
/// <remarks>
/// The world gives it to each entity of a spawn, so that the entity follows its prefab file, in this run and after a
/// save. The entities of a domain have an <see cref="Owner"/> in place of it.
/// </remarks>
internal record struct SpawnedPart : IComponent
{
    public AssetHandle<Prefab> Prefab;

    /// <summary>
    /// Where the prefab was spawned.
    /// </summary>
    public Transform At;

    /// <summary>
    /// The number of the spawn, which the entities of one spawn share.
    /// </summary>
    public int Spawn;

    /// <summary>
    /// How many entities the prefab made in the spawn before this one.
    /// </summary>
    public int Index;
}
