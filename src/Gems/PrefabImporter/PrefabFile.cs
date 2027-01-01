using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Magic.Media;

namespace Magic.PrefabImporter;

/// <summary>
/// A <c>.prefab</c> file as it is written, <c>{ "entities": [ ... ] }</c>.
/// </summary>
[SuppressMessage(
    "Performance",
    "CA1812:Avoid uninstantiated internal classes",
    Justification = "The serializer makes it as it reads a file."
)]
internal sealed class PrefabFile
{
    public ImmutableArray<PrefabFileEntity> Entities { get; set; } = [];
}

/// <summary>
/// One entity of a file: its name in messages, its tags, its components, and the entities under it.
/// </summary>
/// <remarks>
/// When the entity names a prefab, the prefab's parts go under it too.
/// </remarks>
[SuppressMessage(
    "Performance",
    "CA1812:Avoid uninstantiated internal classes",
    Justification = "The serializer makes it as it reads a file."
)]
internal sealed class PrefabFileEntity
{
    public string Name { get; set; } = string.Empty;

    public AssetHandle<Prefab> Prefab { get; set; }

    public ImmutableArray<string> Tags { get; set; } = [];

    public ImmutableArray<PrefabFileComponent> Components { get; set; } = [];

    public ImmutableArray<PrefabFileEntity> Children { get; set; } = [];
}

/// <summary>
/// One component of an entity of a file: the id of its type's asset, and that type's JSON.
/// </summary>
[SuppressMessage(
    "Performance",
    "CA1812:Avoid uninstantiated internal classes",
    Justification = "The serializer makes it as it reads a file."
)]
internal sealed class PrefabFileComponent
{
    public required ulong Id { get; set; }

    public required JsonElement Values { get; set; }
}
