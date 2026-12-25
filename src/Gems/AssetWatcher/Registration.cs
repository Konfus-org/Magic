using Magic.Debugging;
using Magic.Media;
using Magic.Projects;

namespace Magic.AssetWatcher;

public static class Registration
{
    public static void Register(GemDescription gem) =>
        gem.Provides(static services => new Watcher(services.Get<Assets>(), services.Get<Log>()));
}
