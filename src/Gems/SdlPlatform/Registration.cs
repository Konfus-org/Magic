using Magic.Debugging;
using Magic.Files;
using Magic.Gem;
using Magic.Input;
using Magic.Media;
using Magic.Platform;
using Magic.Threading;
using Magic.Worlds;
using static Magic.SdlBindings.SDL3;

namespace Magic.SdlPlatform;

public static class Registration
{
    // The SDL window is made before the parts that use SDL, so it ends after them. Each frame, the window paces the
    // frame, then the input becomes the frame's input.
    public static void Register(GemRegistration gem) =>
        gem.Settings(JsonTypes.Default.WindowSettings, "Window")
            .Settings(JsonTypes.Default.InputSettings, "Input")
            .Provides(static services => new WindowHandoff(hasWindow: !services.Get<App>().IsHeadless))
            .Provides(static services => new SdlWindow(
                services.Get<WindowHandoff>(),
                services.Get<WindowSettings>(),
                services.Get<App>().Name,
                services.Get<Log>()
            ))
            .Provides(static services =>
            {
                // Headless too, SDL starts first.
                SdlWindow sdl = services.Get<SdlWindow>();
                WindowHandoff handoff = services.Get<WindowHandoff>();

                return new Window(
                    handoff.HasWindow ? sdl : null,
                    handoff,
                    services.Get<WindowSettings>(),
                    services.Get<App>(),
                    services.Get<Threads>(),
                    services.Get<Assets>(),
                    services.Get<TimeProvider>(),
                    static wait => SDL_DelayPrecise((ulong)wait.Ticks * 100),
                    services.Get<Log>()
                );
            })
            .Provides<IWindow>(static services => services.Get<Window>())
            .Settings(static services => services.Get<IWindow>(), JsonTypes.Default.IWindow, "Window")
            .Provides(static services => new Clipboard(services.Get<WindowHandoff>(), services.Get<Threads>()))
            .Provides<IClipboard>(static services => services.Get<Clipboard>())
            .Provides(static services => new SdlInputDevices(services.Get<SdlWindow>()))
            .Provides(static services => new Input(
                services.Get<SdlInputDevices>(),
                services.Get<WindowHandoff>(),
                services.Get<WindowSettings>(),
                services.Get<InputSettings>(),
                services.Get<App>(),
                services.Get<World>(),
                services.Get<Log>()
            ))
            .Provides<IInput>(static services => services.Get<Input>())
            .Provides(static services => new Platform(
                services.Get<SdlWindow>(),
                services.Get<WindowHandoff>(),
                services.Get<IFileSystem>(),
                services.Get<Metrics>(),
                services.Get<Log>()
            ))
            .Provides<IOsEvents>(static services => services.Get<Platform>())
            .Provides<IOsShell>(static services => services.Get<Platform>())
            .Update(static services => services.Get<Window>().Update)
            .Update(static services => services.Get<Input>().Update);
}
