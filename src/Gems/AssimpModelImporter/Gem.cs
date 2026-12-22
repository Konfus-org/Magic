using Magic.Projects;

namespace Magic.AssimpModelImporter;

public static class Gem
{
    public static void Register(GemBuilder gem) =>
        gem.EntryPoint(static _ => new EntryPoint()).Importer(static made => made.Importer);
}
