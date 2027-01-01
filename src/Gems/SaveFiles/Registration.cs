using Magic.CLI;
using Magic.Debugging;
using Magic.Ecs;
using Magic.Files;
using Magic.Gem;
using Magic.Projects;
using Magic.Worlds;

namespace Magic.SaveFiles;

public static class Registration
{
    public static void Register(GemRegistration gem) =>
        gem.Provides(static services => new SaveSerializer(
                services.Get<JsonFormat>(),
                services.Get<ComponentTypes>(),
                services.Get<Log>()
            ))
            .Provides<ISaveSerializer>(static services => services.Get<SaveSerializer>())
            .Command(static services =>
                SaveCommands.CreateSaveCommand(
                    GetProject(services),
                    services.Get<World>(),
                    services.Get<IFileSystem>(),
                    services.Get<Folders>(),
                    services.Get<Log>()
                )
            )
            .Command(static services =>
                SaveCommands.CreateLoadCommand(
                    GetProject(services),
                    services.Get<World>(),
                    services.Get<IFileSystem>(),
                    services.Get<Folders>(),
                    services.Get<ITerminal>().Progress
                )
            );

    private static Project GetProject(Services services) =>
        services.Get<App>().Project
        ?? throw new InvalidOperationException("A game is saved only in the run of a project.");
}
