using Magic.Media;
using Magic.Projects;

namespace Magic.DomainImporter;

/// <summary>
/// The gem: it makes the <see cref="Importer"/> that reads <c>.domain</c> files.
/// </summary>
public sealed class EntryPoint(Assets assets) : IGem
{
    public Importer Importer { get; } = new(assets);
}
