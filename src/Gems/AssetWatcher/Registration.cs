using Magic.Debugging;
using Magic.Gem;
using Magic.Media;

namespace Magic.AssetWatcher;

public static class Registration
{
    public static void Register(GemDescription gem) =>
        gem.Provides(static services => new Watcher(services.Get<Assets>(), services.Get<Log>()));
}
