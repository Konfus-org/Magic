using Magic.CLI;
using Magic.Debugging;
using Magic.Ecs;
using Magic.Files;
using Magic.Gem;
using Magic.Projects;
using Magic.Threading;
using Magic.Worlds;

namespace Magic.WorldPersistence;

public static class Registration
{
    public static void Register(GemRegistration gem) =>
        gem.Json(JsonTypes.Default)
            .Provides(static services => new SaveSerializer(
                services.Get<JsonFormat>(),
                services.Get<ComponentTypes>(),
                services.Get<Log>()
            ))
            .Provides(static services => new Persistence(
                services.Get<SaveSerializer>(),
                services.Get<ComponentTypes>(),
                services.Get<Threads>(),
                services.Get<Log>()
            ))
            .Provides<IWorldPersistence>(static services => services.Get<Persistence>())
            .Command(static services =>
                SaveCommands.CreateSaveCommand(
                    GetProject(services),
                    services.Get<World>(),
                    services.Get<Threads>(),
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
