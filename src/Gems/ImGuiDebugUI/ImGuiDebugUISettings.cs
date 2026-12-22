using Magic.Projects;

namespace Magic.ImGuiDebugUI;

/// <summary>
/// How big the debug UI draws.
/// </summary>
public sealed class ImGuiDebugUISettings : ISettings<ImGuiDebugUISettings>
{
    /// <inheritdoc/>
    public static SettingsKeys Keys { get; } = new("Debug");

    /// <summary>
    /// How many times bigger the debug UI draws, its text and its spacing: 2 for twice. 0 takes the display's own scale.
    /// </summary>
    public float UiScale { get; set; }
}
