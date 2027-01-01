using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Magic.Media;

namespace Magic.DomainImporter;

/// <summary>
/// A <c>.domain</c> file as it is written, <c>{ "entities": [ ... ] }</c>.
/// </summary>
[SuppressMessage(
    "Performance",
    "CA1812:Avoid uninstantiated internal classes",
    Justification = "The serializer makes it as it reads a file."
)]
internal sealed class DomainFile
{
    public ImmutableArray<DomainFileEntity> Entities { get; set; } = [];
}

/// <summary>
/// One entity of a file: its name in messages, its tags, its components, and the entities under it.
/// </summary>
/// <remarks>
/// When the entity names a domain, the domain's parts go under it too.
/// </remarks>
[SuppressMessage(
    "Performance",
    "CA1812:Avoid uninstantiated internal classes",
    Justification = "The serializer makes it as it reads a file."
)]
internal sealed class DomainFileEntity
{
    public string Name { get; set; } = string.Empty;

    public AssetHandle<Domain> Domain { get; set; }

    public ImmutableArray<string> Tags { get; set; } = [];

    public ImmutableArray<DomainFileComponent> Components { get; set; } = [];

    public ImmutableArray<DomainFileEntity> Children { get; set; } = [];
}

/// <summary>
/// One component of an entity of a file: the id of its type's asset, and that type's JSON.
/// </summary>
[SuppressMessage(
    "Performance",
    "CA1812:Avoid uninstantiated internal classes",
    Justification = "The serializer makes it as it reads a file."
)]
internal sealed class DomainFileComponent
{
    public required ulong Id { get; set; }

    public required JsonElement Values { get; set; }
}
