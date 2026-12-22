using Magic.Projects;
using Magic.Scripting;

namespace Magic.CSharpScripting;

/// <summary>
/// The gem of C# scripts: it makes a copy of the script class of each <c>.cs</c> file that an entity has, and gives
/// the typed systems over the entities.
/// </summary>
/// <remarks>
/// It needs the ScriptStreamer gem, which runs the copies, so that gem loads with it.
/// </remarks>
public static class Gem
{
    public static void Register(GemBuilder gem) =>
        gem.EntryPoint(static services => new CSharpFactory(services.Get<Scripts>()))
            .ScriptFactory(static made => made);
}
