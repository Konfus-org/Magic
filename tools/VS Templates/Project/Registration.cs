using Magic.Gem;
using Samples.ProjectName.Scripts;

namespace Samples.ProjectName;

public static class Registration
{
    // The code of a project is a gem, which Magic loads after the gems that the project lists. It gives the classes of
    // the project's C# scripts, and can give settings, which the CLI sets. The build finds this class by its name, in
    // the root namespace.
    public static void Register(GemRegistration gem) => gem.Json(JsonTypes.Default).Script<Turn>();
}
