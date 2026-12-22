using Magic.Files;
using Magic.Input;
using Magic.Media;
using Magic.Platform;
using Magic.Projects;
using Magic.Threading;
using Magic.Worlds;

namespace Magic.SdlPlatform;

public static class Gem
{
    public static void Register(GemBuilder gem)
    {
        gem.Json(SdlPlatformJson.Default);
        gem.Settings(SdlPlatformJson.Default.SdlPlatformSettings);
        gem.EntryPoint(static services => new EntryPoint(
                services.Get<SdlPlatformSettings>(),
                services.Get<App>(),
                services.Get<Threads>(),
                services.Get<Assets>(),
                services.Get<IFileSystem>(),
                services.Get<World>()
            ))
            .Settings<IWindow>(static made => made.Window, SdlPlatformJson.Default.IWindow, new("Window"))
            .Provides<IWindow>(static made => made.Window)
            .Provides<IClipboard>(static made => made.Clipboard)
            .Provides<IInput>(static made => made.Input)
            .Provides<IPlatform>(static made => made.Platform);
    }
}
