using Magic.Media;
using Magic.Projects;

namespace Magic.AssetWatcher;

public static class Gem
{
    public static void Register(GemBuilder gem) =>
        gem.EntryPoint(static services => new Watcher(services.Get<Assets>()));
}
