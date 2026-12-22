using Magic.Media;

namespace Magic.DomainImporter;

/// <summary>
/// The gem: it makes the <see cref="Importer"/> that reads <c>.domain</c> files.
/// </summary>
public sealed class EntryPoint(Assets assets)
{
    public Importer Importer { get; } = new(assets);
}
