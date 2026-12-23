using Magic.Projects;

namespace Magic.CommandLine;

/// <summary>
/// The Cli gem: the commands that a person types, pipes in or an editor sends.
/// </summary>
public static class Registration
{
    public static void Register(GemDescription gem) =>
        gem.Provides(static services => new Cli(services)).Update(static services => services.Get<Cli>().Update);
}
