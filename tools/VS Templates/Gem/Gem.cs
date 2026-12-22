using Magic.Projects;

namespace Magic.GemName;

/// <summary>
/// What the gem gives Magic. The build finds this class by its name, in the root namespace.
/// </summary>
/// <remarks>
/// A gem that gives only data, such as JSON types, settings or scripts, needs no <c>EntryPoint</c>.
/// </remarks>
public static class Gem
{
    public static void Register(GemBuilder gem)
    {
        gem.Json(GemNameJson.Default);
        gem.Settings(GemNameJson.Default.GemNameSettings);
        gem.EntryPoint(static services => new EntryPoint(services.Get<GemNameSettings>()));
    }
}
