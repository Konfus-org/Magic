using Magic.Debugging;
using Magic.Projects;

namespace Magic.GemName;

/// <summary>
/// What the gem gives Magic.
/// </summary>
/// <remarks>
/// The build finds this class by its name, in the root namespace.
/// It only describes. A part, such as <see cref="Heartbeat"/>, holds the gem's state for one run: Magic makes it one
/// time and ends it with the run. A gem that gives only data, such as settings or scripts, makes no part.
/// </remarks>
public static class Registration
{
    public static void Register(GemDescription gem) =>
        gem.Settings(Contracts.Default.GemNameSettings, "GemName")
            .Provides(static services => new Heartbeat(services.Get<GemNameSettings>(), services.Get<Log>()))
            .Update(static services => services.Get<Heartbeat>().Beat);
}
