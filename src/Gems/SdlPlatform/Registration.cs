using Magic.Debugging;
using Magic.Files;
using Magic.Input;
using Magic.Media;
using Magic.Platform;
using Magic.Projects;
using Magic.Threading;
using Magic.Worlds;

namespace Magic.SdlPlatform;

public static class Registration
{
    // The SDL window is made first, so it ends last, after the input and the platform. Each frame, the window paces
    // the frame, then the input becomes the frame's input.
    public static void Register(GemDescription gem) =>
        gem.Settings(Contracts.Default.SdlPlatformSettings, "Window")
            .Settings(Contracts.Default.InputSettings, "Input")
            .Provides(static services =>
            {
                App app = services.Get<App>();

                return new SdlWindow(
                    services.Get<SdlPlatformSettings>(),
                    app.Name,
                    app.IsHeadless,
                    services.Get<Log>()
                );
            })
            .Provides(static services => new Window(
                services.Get<SdlWindow>(),
                services.Get<SdlPlatformSettings>(),
                services.Get<App>(),
                services.Get<Threads>(),
                services.Get<Assets>(),
                services.Get<Log>()
            ))
            .Provides<IWindow>(static services => services.Get<Window>())
            .Settings(static services => services.Get<IWindow>(), Contracts.Default.IWindow, "Window")
            .Provides(static services => new Clipboard(services.Get<SdlWindow>(), services.Get<Threads>()))
            .Provides<IClipboard>(static services => services.Get<Clipboard>())
            .Provides(static services => new Input(
                services.Get<SdlWindow>(),
                services.Get<SdlPlatformSettings>(),
                services.Get<InputSettings>(),
                services.Get<App>(),
                services.Get<World>(),
                services.Get<Log>()
            ))
            .Provides<IInput>(static services => services.Get<Input>())
            .Provides(static services => new Platform(
                services.Get<SdlWindow>(),
                services.Get<IFileSystem>(),
                services.Get<Metrics>(),
                services.Get<Log>()
            ))
            .Provides<IPlatform>(static services => services.Get<Platform>())
            .Update(static services => services.Get<Window>().Update)
            .Update(static services => services.Get<Input>().Update);
}
