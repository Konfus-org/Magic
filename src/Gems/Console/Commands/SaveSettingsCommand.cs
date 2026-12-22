using System.CommandLine;
using Magic.Projects;

namespace Magic.CommandLine.Commands;

/// <summary>
/// <c>save settings</c>: saves the settings that differ from their defaults for this user and project.
/// </summary>
/// <remarks>
/// The project opens with them from then on. The command is the subcommand of <c>save</c>, which a gem can give an
/// argument for the saves of the game.
/// </remarks>
internal static class SaveSettingsCommand
{
    internal static Command Create(Settings settings)
    {
        Command command = new(
            "settings",
            "Saves the settings that differ from their defaults, for this user and project"
        );
        command.SetAction((_, _) => settings.SaveAsync(CancellationToken.None));

        return command;
    }
}
