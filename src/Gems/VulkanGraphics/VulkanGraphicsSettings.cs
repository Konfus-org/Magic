using System.ComponentModel;
using Magic.Configuration;

namespace Magic.VulkanGraphics;

/// <summary>
/// How frames reach the window, and the GPU that draws them.
/// </summary>
[Category("Window")]
public sealed class VulkanGraphicsSettings : ISettings
{
    /// <summary>
    /// Whether a frame waits for the display to show it, which caps the frame rate at the display's and never tears.
    /// Off, frames show as fast as they are drawn, and can tear.
    /// </summary>
    public bool IsVSyncOn { get; set; }

    /// <summary>
    /// The GPU that draws, by a part of its name as the log gives it, such as RTX or Intel; empty for the fastest. A
    /// name no GPU that can draw has leaves the fastest, with a warning.
    /// </summary>
    [Category("Rendering")]
    [RequireRestart]
    public string Gpu { get; set; } = string.Empty;

    /// <summary>
    /// Whether the validation layer checks each Vulkan call, in any build. It needs the layer from the Vulkan SDK.
    /// Off by default, also in a Debug build: the layer takes about a third of the render thread's frame.
    /// </summary>
    [Category("Debug")]
    [RequireRestart]
    public bool IsValidationOn { get; set; }

    /// <summary>
    /// Whether the validation layer also looks for missing barriers and other hazards between GPU commands, in any
    /// build. It turns the layer on. It needs the layer from the Vulkan SDK.
    /// </summary>
    [Category("Debug")]
    [RequireRestart]
    public bool IsSyncValidationOn { get; set; }
}
