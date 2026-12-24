using Magic.CommandLine;
using Magic.Files;
using Magic.Projects;
using Magic.Worlds;

namespace Magic.SaveFiles;

public static class Registration
{
    public static void Register(GemDescription gem) =>
        gem.Provides<ISaveSerializer>(static _ => new SaveSerializer())
            .Provides(static services => new SaveCommands(
                services.Get<App>().Project
                    ?? throw new InvalidOperationException("A game is saved only in the run of a project."),
                services.Get<World>(),
                services.Get<IFileSystem>(),
                services.Get<ITerminal>().Progress
            ))
            .Command(static services => services.Get<SaveCommands>().CreateSave())
            .Command(static services => services.Get<SaveCommands>().CreateLoad());
}
