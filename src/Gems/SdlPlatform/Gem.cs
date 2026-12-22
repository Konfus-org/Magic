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
        gem.Settings<SdlPlatformSettings>(
            new("Window")
            {
                Restart = [nameof(SdlPlatformSettings.WindowedSize)],
                Categories = new Dictionary<string, string>
                {
                    [nameof(SdlPlatformSettings.IsPausedWhenUnfocused)] = "World",
                    [nameof(SdlPlatformSettings.MouseSensitivity)] = "Input",
                    [nameof(SdlPlatformSettings.MouseSmoothing)] = "Input",
                    [nameof(SdlPlatformSettings.StickDeadZone)] = "Input",
                    [nameof(SdlPlatformSettings.StickCurve)] = "Input",
                },
            }
        );
        gem.EntryPoint(static services => new EntryPoint(
                services.Get<SdlPlatformSettings>(),
                services.Get<App>(),
                services.Get<Threads>(),
                services.Get<Assets>(),
                services.Get<IFileSystem>(),
                services.Get<World>()
            ))
            .Settings<IWindow>(static made => made.Window, new("Window"))
            .Provides<IWindow>(static made => made.Window)
            .Provides<IClipboard>(static made => made.Clipboard)
            .Provides<IInput>(static made => made.Input)
            .Provides<IPlatform>(static made => made.Platform);
    }
}
