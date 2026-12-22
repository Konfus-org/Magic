using Magic.Media;
using Magic.Projects;

namespace Magic.DomainImporter;

public static class Gem
{
    public static void Register(GemBuilder gem) =>
        gem.EntryPoint(static services => new EntryPoint(services.Get<Assets>()))
            .Importer(static made => made.Importer);
}
