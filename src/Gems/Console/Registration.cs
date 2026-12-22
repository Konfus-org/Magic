using Magic.Projects;

namespace Magic.CommandLine;

/// <summary>
/// The console gem: the commands that a person types, pipes in or an editor sends.
/// </summary>
public static class Registration
{
    public static void Register(GemDescription gem) =>
        gem.Provides(static services => new CommandConsole(services))
            .Provides<IConsole>(static services => services.Get<CommandConsole>())
            .Update(static services => services.Get<CommandConsole>().Update);
}
