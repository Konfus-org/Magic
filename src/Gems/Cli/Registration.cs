using System.CommandLine;
using Magic.CommandLine.Commands;
using Magic.Debugging;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Events;
using Magic.Files;
using Magic.Gem;
using Magic.Graphics;
using Magic.Graphics.Graph;
using Magic.Graphics.Shaders;
using Magic.Media;
using Magic.Projects;
using Magic.Setting;
using Magic.Threading;
using Magic.Utils;
using Magic.Worlds;
using GemServices = Magic.Gem.Services;

namespace Magic.CommandLine;

/// <summary>
/// The Cli gem: the commands that a person types, pipes in or an editor sends.
/// </summary>
public static class Registration
{
    public static void Register(GemDescription gem) =>
        gem.Provides(static services => new Cli(
                services.Get<StartedGems>(),
                services.Get<Settings>(),
                services.Get<IFileSystem>(),
                services.Get<World>(),
                services.Get<JsonDialect>(),
                services.Get<App>(),
                services.Get<Assets>(),
                services.Get<Threads>(),
                services.Get<ITerminal>(),
                services.Get<Log>()
            ))
            .Update(static services => services.Get<Cli>().Update)
            .Provides(static services => new ScreenshotCommand(
                services.Get<EventCoordinator>(),
                services.Get<ITerminal>()
            ))
            .Update(static services => services.Get<ScreenshotCommand>().Update)
            .Provides(static services => new SetCommand(
                services.Get<App>(),
                services.Get<Settings>(),
                services.Get<Assets>(),
                services.Get<World>(),
                services.Get<JsonDialect>(),
                services.Get<Threads>(),
                services.Find<IShaderCompiler>(),
                GetProgress(services),
                services.Get<Log>()
            ))
            .Update(static services => services.Get<SetCommand>().Update)
            .Command(static services =>
                OpenCommand.CreateCommand(
                    services.Get<App>(),
                    services.Get<IFileSystem>(),
                    services.Get<JsonDialect>(),
                    services.Get<Assets>(),
                    services.Get<World>(),
                    GetProgress(services),
                    services.Get<Log>()
                )
            )
            .Command(static services => new Command("new", "Makes the file of an asset")
            {
                AssetCommand.CreateCommand(
                    services.Get<App>(),
                    services.Get<IFileSystem>(),
                    services.Get<JsonDialect>(),
                    services.Get<Assets>(),
                    services.Get<Threads>(),
                    services.Get<ITerminal>(),
                    GetProgress(services),
                    services.Get<Log>()
                ),
            })
            .Command(static services => services.Get<ScreenshotCommand>().CreateCommand())
            .Command(static services => CreateSaveCommand(services.Get<Settings>()))
            .Command(static services =>
                BakeCommand.CreateCommand(
                    services.Get<App>(),
                    services.Get<Assets>(),
                    GetProgress(services),
                    services.Get<Log>()
                )
            )
            .Command(static services =>
                ImportCommand.CreateCommand(
                    services.Get<App>(),
                    GetProject(services),
                    services.Get<IFileSystem>(),
                    services.Get<JsonDialect>(),
                    services.Get<Assets>(),
                    services.Get<ITerminal>(),
                    GetProgress(services),
                    services.Get<Log>()
                )
            )
            .Command(static services =>
                ExportCommand.CreateCommand(
                    services.Get<App>(),
                    services.Get<Assets>(),
                    GetProgress(services),
                    services.Get<Log>()
                )
            )
            .Command(static services => services.Get<SetCommand>().CreateCommand())
            .Command(static services =>
                ResetCommand.CreateCommand(services.Get<Settings>(), services.Get<JsonDialect>(), services.Get<Log>())
            )
            .Command(static services =>
                SpawnCommand.CreateCommand(
                    services.Get<World>(),
                    services.Get<Assets>(),
                    services.Get<JsonDialect>(),
                    services.Get<ITerminal>(),
                    services.Get<Log>()
                )
            )
            .Command(static services =>
                WaitCommand.CreateCommand(
                    services.Get<World>(),
                    services.Get<Threads>(),
                    services.Get<TimeProvider>(),
                    services.Get<RenderGraph>(),
                    services.Get<FrameHandoff>(),
                    services.Get<Log>()
                )
            )
            .Command(static services =>
                GoToCommand.CreateCommand(
                    services.Get<Assets>(),
                    services.Get<World>(),
                    services.Get<Threads>(),
                    GetProgress(services),
                    services.Get<Log>()
                )
            )
            .Command(static services =>
                FlushCommand.CreateCommand(
                    services.Get<RenderGraph>(),
                    services.Get<World>(),
                    services.Get<FrameHandoff>()
                )
            )
            .Command(static services => CreateExitCommand(services.Get<App>(), services.Get<Log>()))
            .Command(static services => CreateRestartCommand(services.Get<App>(), services.Get<Log>()))
            .Command(static services => GemsQuery.CreateCommand(services.Get<StartedGems>()))
            .Command(static services =>
                DomainQuery.CreateCommand(
                    services.Get<App>(),
                    GetProject(services),
                    services.Get<IFileSystem>(),
                    services.Get<Assets>(),
                    services.Get<World>(),
                    services.Get<JsonDialect>(),
                    services.Get<TagNames>(),
                    services.Get<Log>()
                )
            )
            .Command(static services =>
                ComponentsQuery.CreateCommand(
                    services.Get<JsonDialect>(),
                    services.Get<ComponentDefinitions>(),
                    services.Get<Log>()
                )
            )
            .Command(static services => AssetQuery.CreateCommand(services.Get<Assets>(), services.Get<Log>()))
            .Command(static services =>
                SettingsQuery.CreateCommand(services.Get<Settings>(), services.Get<JsonDialect>())
            )
            .Command(static services => WorldQuery.CreateCommand(services.Get<Assets>(), services.Get<World>()))
            .Command(static services => MetricsQuery.CreateCommand(services.Get<MetricsSampler>(), services.Get<Log>()))
            .Command(static services =>
                ResourcesQuery.CreateCommand(
                    services.Get<RenderGraph>(),
                    services.Get<Log>(),
                    services.Get<App>().Lifetime
                )
            );

    // save settings: saves the settings that differ from their defaults for this user and project, which opens with
    // them from then on. It is a subcommand of save, which a gem can give an argument for the saves of the game.
    private static Command CreateSaveCommand(Settings settings)
    {
        Command command = new(
            "settings",
            "Saves the settings that differ from their defaults, for this user and project"
        );
        command.SetAction((_, _) => settings.SaveAsync(CancellationToken.None));

        return new("save", "Saves what the run holds") { command };
    }

    // exit: ends the run and exits; with --now, exits the process at once, without ending the run.
    private static Command CreateExitCommand(App app, Log log)
    {
        Option<bool> now = new("--now") { Description = "Exit at once, without ending the run" };
        Command command = new("exit", "Ends the run and exits") { now };
        command.SetAction(parsed =>
        {
            if (parsed.GetValue(now))
                app.ExitNow("exit --now");
            else
            {
                log.Info("Exiting.");
                app.Exit();
            }
        });

        return command;
    }

    // restart: a build of a gem or of the project's code changes nothing in a run, so this is how the new build
    // starts. The world stays where it was.
    private static Command CreateRestartCommand(App app, Log log)
    {
        Command command = new("restart", "Ends the run and runs the project again on the code that is built now");
        command.SetAction(_ =>
        {
            log.Info("Restarting.");
            app.Restart();
        });

        return command;
    }

    private static IProgress<LoadProgress> GetProgress(GemServices services) => services.Get<ITerminal>().Progress;

    // The project of the run. A run starts only for a project, so the commands need no answer for a run without one.
    private static Project GetProject(GemServices services) =>
        services.Get<App>().Project
        ?? throw new InvalidOperationException("The CLI runs only in the run of a project.");
}
