using Magic.Debugging;
using Magic.Gem;

namespace Magic.GemName;

public static class Registration
{
    // Register only describes what the gem gives Magic. A part, such as Heartbeat, holds the gem's state for one run:
    // Magic makes it one time and ends it with the run. A gem that gives only data, such as settings or scripts, makes
    // no part. The build finds this class by its name, in the root namespace.
    // The category of the settings is their subject: Rendering, Window, Input, World, Scripts or Debug.
    public static void Register(GemRegistration gem) =>
        gem.Settings(JsonTypes.Default.GemNameSettings, "Debug.GemName")
            .Provides(static services => new Heartbeat(services.Get<GemNameSettings>(), services.Get<Log>()))
            .Update(static services => services.Get<Heartbeat>().Beat);
}
