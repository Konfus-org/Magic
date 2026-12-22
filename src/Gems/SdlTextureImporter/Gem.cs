using Magic.Projects;

namespace Magic.SdlTextureImporter;

public static class Gem
{
    public static void Register(GemBuilder gem) =>
        gem.EntryPoint(static _ => new EntryPoint())
            .Importer(static made => made.Importer)
            .Exporter(static made => made.Exporter);
}
