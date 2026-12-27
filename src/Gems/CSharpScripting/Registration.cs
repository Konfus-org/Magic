using Magic.Gem;
using Magic.Scripting;

namespace Magic.CSharpScripting;

public static class Registration
{
    public static void Register(GemDescription gem) =>
        gem.Provides(static services => new Importer(services.Get<ScriptTypes>()));
}
