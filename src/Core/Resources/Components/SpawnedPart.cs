using Magic.Ecs;
using Magic.Media;

namespace Magic.Resources.Components;

// The prefab that the game spawned an entity from, where, and which of its parts the entity is. The world gives it to
// each entity of a spawn, so that the entity follows its prefab file, in this run and after a save. The entities of a
// domain have an Owner in place of it.
internal record struct SpawnedPart : IComponent
{
    public AssetHandle<Prefab> Prefab;

    // Where the prefab was spawned.
    public Transform At;

    // The number of the spawn, which the entities of one spawn share.
    public int Spawn;

    // How many entities the prefab made in the spawn before this one.
    public int Index;
}
