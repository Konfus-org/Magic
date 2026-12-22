using Magic.Media;
using Magic.Projects;

namespace Magic.PrefabImporter;

public static class Gem
{
    public static void Register(GemBuilder gem)
    {
        gem.Json(PrefabImporterJson.Default);
        gem.EntryPoint(static services => new EntryPoint(services.Get<Assets>()))
            .Importer(static made => made.Importer)
            .Exporter(static made => made.Exporter);
    }
}
