using Magic.Debugging;
using Magic.Files;
using Magic.Gem;
using Magic.Platform;

namespace Magic.RenderDoc;

public static class Registration
{
    public static void Register(GemRegistration gem) =>
        gem.Provides(static services => new Captures(
                RenderDocApi.Find(),
                services.Find<IWindow>() is not null && services.Get<App>().Window is not null,
                services.Get<Folders>(),
                services.Get<TimeProvider>(),
                services.Get<Log>()
            ))
            .Update(static services => services.Get<Captures>().LogWritten)
            .Command(static services => services.Get<Captures>().CreateCommand());
}
