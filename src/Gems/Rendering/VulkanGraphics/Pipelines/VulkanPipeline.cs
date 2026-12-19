using Vortice.Vulkan;

namespace Magic.VulkanGraphics.Pipelines;

/// <summary>
/// A pipeline as Vulkan holds it, and whether it computes or draws.
/// </summary>
internal sealed class VulkanPipeline
{
    public required VkPipeline Pipeline { get; init; }

    public required VkPipelineBindPoint BindPoint { get; init; }
}
