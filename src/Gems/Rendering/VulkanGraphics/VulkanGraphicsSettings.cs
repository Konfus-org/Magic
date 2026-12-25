using Magic.Projects;

namespace Magic.VulkanGraphics;

/// <summary>
/// How frames reach the window, and the GPU that draws them.
/// </summary>
public sealed class VulkanGraphicsSettings
{
    /// <summary>
    /// Whether a frame waits for the display to show it, which caps the frame rate at the display's and never tears.
    /// </summary>
    /// <remarks>
    /// When it is off, frames show as fast as they are drawn, and can tear.
    /// </remarks>
    public bool VSync { get; set; }

    /// <summary>
    /// The GPU that draws, by a part of its name as the log gives it, such as RTX or Intel; empty for the fastest.
    /// </summary>
    /// <remarks>
    /// When no GPU that can draw has the name, the fastest draws, with a warning.
    /// </remarks>
    [Restart]
    public string Gpu { get; set; } = string.Empty;
}
