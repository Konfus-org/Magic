using System.Collections.Immutable;
using Magic.Media;

namespace Magic.Worlds;

/// <summary>
/// The realm that is open in the world: which one, and its domains as its file listed them when it opened.
/// </summary>
public sealed record LoadedRealm(AssetHandle<Realm> Asset, ImmutableArray<RealmDomain> Domains);
