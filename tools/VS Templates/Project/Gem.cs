using Magic.Projects;
using Samples.ProjectName.Scripts;

namespace Samples.ProjectName;

/// <summary>
/// The project's gem, which its code is. Magic loads it after the gems that the project lists.
/// </summary>
/// <remarks>
/// It gives the classes of the project's C# scripts, and can give settings that the console holds. The build finds
/// this class by its name, in the root namespace.
/// </remarks>
public static class Gem
{
    public static void Register(GemBuilder gem)
    {
        gem.Json(ProjectNameJson.Default);
        gem.Script<Turn>();
    }
}
