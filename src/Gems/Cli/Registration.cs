using System.CommandLine;
using Magic.CommandLine.Commands;
using Magic.Events;
using Magic.Files;
using Magic.Media;
using Magic.Projects;
using Magic.Threading;
using Magic.Utils;
using Magic.Worlds;
using GemServices = Magic.Projects.Services;

namespace Magic.CommandLine;

/// <summary>
/// The Cli gem: the commands that a person types, pipes in or an editor sends.
/// </summary>
public static class Registration
{
    public static void Register(GemDescription gem) =>
        gem.Provides(static services => new Cli(services))
            .Update(static services => services.Get<Cli>().Update)
            .Provides(static services => new ScreenshotCommand(
                services.Get<EventCoordinator>(),
                services.Get<ITerminal>()
            ))
            .Update(static services => services.Get<ScreenshotCommand>().Update)
            .Command(static services =>
                new OpenCommand(
                    services.Get<App>(),
                    services.Get<IFileSystem>(),
                    services.Get<Assets>(),
                    services.Get<World>(),
                    GetProgress(services)
                ).Create()
            )
            .Command(static services => new Command("new", "Makes the file of an asset")
            {
                new AssetCommand(
                    services.Get<App>(),
                    services.Get<IFileSystem>(),
                    services.Get<Assets>(),
                    services.Get<Threads>(),
                    services.Get<ITerminal>(),
                    GetProgress(services)
                ).Create(),
            })
            .Command(static services => services.Get<ScreenshotCommand>().Create())
            .Command(static services => new Command("save", "Saves what the run holds")
            {
                new SaveSettingsCommand(services.Get<Settings>()).Create(),
            })
            .Command(static services =>
                new BakeCommand(services.Get<App>(), services.Get<Assets>(), GetProgress(services)).Create()
            )
            .Command(static services =>
                new ImportCommand(
                    services.Get<App>(),
                    GetProject(services),
                    services.Get<IFileSystem>(),
                    services.Get<Assets>(),
                    services.Get<ITerminal>(),
                    GetProgress(services)
                ).Create()
            )
            .Command(static services =>
                new ExportCommand(services.Get<App>(), services.Get<Assets>(), GetProgress(services)).Create()
            )
            .Command(static services =>
                new SetCommand(
                    services.Get<App>(),
                    services.Get<Settings>(),
                    services.Get<Assets>(),
                    services.Get<World>(),
                    services.Get<Threads>(),
                    GetProgress(services)
                ).Create()
            )
            .Command(static services => new ResetCommand(services.Get<Settings>()).Create())
            .Command(static services =>
                new SpawnCommand(services.Get<World>(), services.Get<Assets>(), services.Get<ITerminal>()).Create()
            )
            .Command(static services => new WaitCommand(services.Get<World>(), services.Get<Threads>()).Create())
            .Command(static services =>
                new GoToCommand(
                    services.Get<Assets>(),
                    services.Get<World>(),
                    services.Get<Threads>(),
                    GetProgress(services)
                ).Create()
            )
            .Command(static services => new ExitCommand(services.Get<App>()).Create())
            .Command(static services => new RestartCommand(services.Get<App>()).Create())
            .Command(static services =>
                new DomainQuery(
                    services.Get<App>(),
                    GetProject(services),
                    services.Get<IFileSystem>(),
                    services.Get<Assets>(),
                    services.Get<World>()
                ).Create()
            )
            .Command(static _ => ComponentsQuery.Create())
            .Command(static services => new AssetQuery(services.Get<Assets>()).Create())
            .Command(static services => new SettingsQuery(services.Get<Settings>()).Create())
            .Command(static services => new WorldQuery(services.Get<Assets>(), services.Get<World>()).Create());

    private static IProgress<LoadProgress> GetProgress(GemServices services) => services.Get<ITerminal>().Progress;

    // The project of the run. A run starts only for a project, so the commands need no answer for a run without one.
    private static Project GetProject(GemServices services) =>
        services.Get<App>().Project
        ?? throw new InvalidOperationException("The CLI runs only in the run of a project.");
}
