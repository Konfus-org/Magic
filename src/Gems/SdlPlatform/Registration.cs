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

                return new SdlWindow(services.Get<SdlPlatformSettings>(), app.Name, app.IsHeadless);
            })
            .Provides(static services =>
            {
                App app = services.Get<App>();

                return new Window(
                    services.Get<SdlWindow>(),
                    services.Get<SdlPlatformSettings>(),
                    app.Name,
                    app,
                    services.Get<Threads>(),
                    services.Get<Assets>()
                );
            })
            .Provides<IWindow>(static services => services.Get<Window>())
            .Settings(static services => services.Get<IWindow>(), Contracts.Default.IWindow, "Window")
            .Provides<IClipboard>(static services => new Clipboard(services.Get<SdlWindow>(), services.Get<Threads>()))
            .Provides(static services => new Input(
                services.Get<SdlWindow>(),
                services.Get<SdlPlatformSettings>(),
                services.Get<InputSettings>(),
                services.Get<App>(),
                services.Get<World>()
            ))
            .Provides<IInput>(static services => services.Get<Input>())
            .Provides<IPlatform>(static services => new Platform(
                services.Get<SdlWindow>(),
                services.Get<IFileSystem>()
            ))
            .Update(static services => services.Get<Window>().Update)
            .Update(static services => services.Get<Input>().Update);
}
