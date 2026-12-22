using Magic.Projects;
using Magic.Scripting;

namespace Magic.CSharpScripting;

/// <summary>
/// The gem of C# scripts: it reads each <c>.cs</c> file as the script class of its name, and gives the typed systems
/// over the entities.
/// </summary>
/// <remarks>
/// It needs the ScriptStreamer gem, which runs the copies, so that gem loads with it.
/// </remarks>
public static class Registration
{
    public static void Register(GemDescription gem) =>
        gem.Provides(static services => new Importer(services.Get<Scripts>()));
}
