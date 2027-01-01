using System.Collections.Immutable;
using System.Numerics;
using Magic.Ecs;
using Magic.Media;

namespace Magic.WorldPersistence;

// A game save: the open realm, each loaded domain with how its entities differ from its file, the entities of no domain, and the time.
internal sealed record SaveData(
    AssetHandle<Realm> Realm,
    ImmutableArray<SavedDomain> Domains,
    ImmutableArray<EntityComponentCollection> Made,
    bool IsPaused,
    float TimeScale
);

// One loaded domain of a save. An entity is named by its place in LoadedDomain.Entities, which is the same in each
// run while the file of the domain stays as it is.
internal sealed record SavedDomain(
    AssetHandle<Domain> Asset,
    Vector3 Position,
    IReadOnlyDictionary<int, EntityChange> Changed,
    ImmutableArray<int> Gone
);

// What differs in one entity of a domain: the components that it gained or changed, and the types that it lost.
internal sealed record EntityChange(EntityComponentCollection Set, ImmutableArray<Type> Removed);
