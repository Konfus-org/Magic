using Magic.Projects;

namespace Magic.CommandLine.Commands;

/// <summary>
/// <c>save settings</c>: saves the settings that differ from their defaults for this user and project.
/// </summary>
/// <remarks>
/// The project opens with them from then on. The command is the subcommand of <c>save</c>, which a gem can give an
/// argument for the saves of the game.
/// </remarks>
internal sealed class SaveSettingsCommand(SettingsManager settings)
{
    [ConsoleCommand("save settings", "Saves the settings that differ from their defaults, for this user and project")]
    public Task SaveSettingsAsync() => settings.SaveAsync(CancellationToken.None);
}
