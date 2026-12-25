namespace Magic.ImGuiDebugUI;

/// <summary>
/// How big the debug UI draws.
/// </summary>
public sealed class ImGuiDebugUISettings
{
    /// <summary>
    /// How many times bigger the debug UI draws, its text and its spacing: 2 for twice, and 0 for the display's own
    /// scale.
    /// </summary>
    public float UiScale { get; set; }
}
