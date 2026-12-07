namespace Magic.Projects;

/// <summary>
/// A settings member that its gem reads only when the gem is made.
/// </summary>
/// <remarks>
/// A change from the console or the settings window restarts the run, so the gem is made again with the new value.
/// Code that writes the property itself does not restart the run. To restart, set <see cref="SettingProperty.Value"/>.
/// </remarks>
[AttributeUsage(AttributeTargets.Property)]
public sealed class RequireRestartAttribute : Attribute;
