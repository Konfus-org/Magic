using Magic.Files;
using Magic.Media;
using Magic.Projects;

namespace Magic.DomainImporter;

public static class Registration
{
    public static void Register(GemDescription gem) =>
        gem.Provides(static services => new Importer(services.Get<Assets>(), services.Get<JsonDialect>()));
}
