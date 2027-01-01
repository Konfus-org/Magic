using Magic.Debugging;
using Magic.Files;
using Magic.Gem;
using Magic.Media;

namespace Magic.AssetWatcher;

public static class Registration
{
    public static void Register(GemRegistration gem) =>
        gem.Provides(static services => new Watcher(
            services.Get<Assets>(),
            services.Get<IFileSystem>(),
            services.Get<TimeProvider>(),
            services.Get<Log>()
        ));
}
