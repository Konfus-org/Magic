namespace Magic.Projects;

/// <summary>
/// Marks a property of a gem's settings that the gem reads only when it is made.
/// </summary>
/// <remarks>
/// A change through <see cref="SettingProperty"/>, as the console makes, logs a warning and restarts the run, so the
/// gem is made again with the new value. A Release build does not restart: the value applies at the next start. Code
/// that writes the property itself does neither.
/// </remarks>
[AttributeUsage(AttributeTargets.Property)]
public sealed class RestartAttribute : Attribute;
