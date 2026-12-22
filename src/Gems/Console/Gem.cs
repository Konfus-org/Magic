using Magic.Projects;

namespace Magic.CommandLine;

/// <summary>
/// The console gem: the commands that a person types, pipes in or an editor sends.
/// </summary>
public static class Gem
{
    public static void Register(GemBuilder gem) =>
        gem.EntryPoint(static services => new EntryPoint(services)).Provides<IConsole>(static made => made);
}
