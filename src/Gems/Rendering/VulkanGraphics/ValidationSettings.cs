using Magic.Projects;

namespace Magic.VulkanGraphics;

/// <summary>
/// What the Khronos validation layer checks. It needs the layer from the Vulkan SDK.
/// </summary>
public sealed class ValidationSettings : ISettings<ValidationSettings>
{
    /// <inheritdoc/>
    public static SettingsKeys Keys { get; } =
        new("Rendering.Validation") { Restart = [nameof(Enabled), nameof(Sync)] };

    /// <summary>
    /// Whether the validation layer checks each Vulkan call, in any build. Off by default, also in a Debug build: the
    /// layer takes about a third of the render thread's frame.
    /// </summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// Whether the validation layer also looks for missing barriers and other hazards between GPU commands, in any
    /// build. It turns the layer on.
    /// </summary>
    public bool Sync { get; set; }
}
