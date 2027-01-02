using Vortice.Vulkan;

namespace Magic.VulkanGraphics.Pipelines;

// A pipeline as Vulkan holds it, and whether it computes or draws.
internal sealed class VulkanPipeline
{
    public required VkPipeline Pipeline { get; init; }

    public required VkPipelineBindPoint BindPoint { get; init; }
}
