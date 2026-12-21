namespace Magic.Projects;

/// <summary>
/// A settings member that its gem reads only when the gem is made.
/// </summary>
/// <remarks>
/// A change from the console or the settings window logs a warning and restarts the run, so the gem is made again
/// with the new value. A Release build does not restart: the value applies at the next start. Code that writes the
/// property itself does neither. To warn and restart, set <see cref="SettingProperty.Value"/>.
/// </remarks>
[AttributeUsage(AttributeTargets.Property)]
public sealed class RequireRestartAttribute : Attribute;
