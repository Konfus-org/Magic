using Magic.Projects;

namespace Magic.VulkanGraphics;

/// <summary>
/// What the Khronos validation layer checks.
/// </summary>
/// <remarks>
/// It needs the layer from the Vulkan SDK.
/// </remarks>
public sealed class ValidationSettings
{
    /// <summary>
    /// Whether the validation layer checks each Vulkan call, in any build.
    /// </summary>
    /// <remarks>
    /// It is off by default, also in a Debug build: the layer takes about a third of the render thread's frame.
    /// </remarks>
    [Restart]
    public bool Enabled { get; set; }

    /// <summary>
    /// Whether the validation layer also looks for missing barriers and other hazards between GPU commands, in any
    /// build.
    /// </summary>
    /// <remarks>
    /// It turns the layer on.
    /// </remarks>
    [Restart]
    public bool Sync { get; set; }
}
