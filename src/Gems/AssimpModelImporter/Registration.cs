using Magic.Gem;

namespace Magic.AssimpModelImporter;

public static class Registration
{
    public static void Register(GemDescription gem) => gem.Provides(static _ => new Importer());
}
