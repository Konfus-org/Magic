namespace Magic.Projects;

/// <summary>
/// How the console, <c>--configure</c> and the settings file reach the properties of one type of settings.
/// </summary>
/// <remarks>
/// <para>
/// The key of a property is its category and its name, as <c>Rendering.Resolution</c>. A list names each property by
/// its name in C#: <c>Restart = [nameof(ValidationSettings.Enabled)]</c>.
/// </para>
/// <para>
/// A property in <see cref="Restart"/> is one that its gem reads only when the gem is made. A change from the console
/// logs a warning and restarts the run, so the gem is made again with the new value. A Release build does not restart:
/// the value applies at the next start. Code that writes the property itself does neither. To warn and restart, set
/// <see cref="SettingProperty.Value"/>.
/// </para>
/// </remarks>
public sealed record SettingsKeys(string Category)
{
    /// <summary>
    /// The properties that the gem reads only when it is made.
    /// </summary>
    public IReadOnlyList<string> Restart { get; init; } = [];

    /// <summary>
    /// The properties that the settings file does not keep: they last only while the process runs.
    /// </summary>
    public IReadOnlyList<string> NotSaved { get; init; } = [];

    /// <summary>
    /// The properties under a category of their own, each by its name, as the input settings of the window.
    /// </summary>
    public IReadOnlyDictionary<string, string> Categories { get; init; } = new Dictionary<string, string>();
}
