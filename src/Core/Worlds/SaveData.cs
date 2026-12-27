using System.Collections.Immutable;
using Magic.Media;

namespace Magic.Worlds;

/// <summary>
/// A game save as the world takes it and puts it back, and as the save serializer writes and reads it: the open
/// domains, and the changes to them.
/// </summary>
/// <remarks>
/// The changes are what the world differs by from the entities that the files of the domains and of the spawned prefabs
/// make. The components in them are values that the world copied, so a writer must finish before the next save frees the
/// script state that those values refer to.
/// </remarks>
public sealed record SaveData(ImmutableArray<AssetHandle<Domain>> Domains, WorldChanges Changes);
