using Magic.Projects;

namespace Magic.SdlTextureImporter;

public static class Registration
{
    public static void Register(GemDescription gem) =>
        gem.Provides(static _ => new Importer()).Provides(static _ => new Exporter());
}
