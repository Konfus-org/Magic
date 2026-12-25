using Magic.Debugging;
using Magic.Platform;
using Magic.Projects;

namespace Magic.RenderDoc;

public static class Registration
{
    public static void Register(GemDescription gem) =>
        gem.Provides(static services => new Captures(
                services.Find<IWindow>() is not null && services.Get<App>().Window is not null,
                services.Get<Log>()
            ))
            .Update(static services => services.Get<Captures>().LogWritten)
            .Command(static services => services.Get<Captures>().CreateCommand());
}
