using Magic.Graphics.Api;
using Magic.Media;
using Magic.Utils;
using Magic.VulkanGraphics.Device;
using Vortice.Vulkan;

namespace Magic.VulkanGraphics.Heap;

/// <summary>
/// Makes, holds and frees the samplers of the heap, by the ids of their handles.
/// </summary>
internal sealed unsafe class VulkanSamplers(VulkanDevice device, VulkanHeap heap)
    : Slots<VkSampler?>(VulkanHeap.Samplers)
{
    private const float LodClampNone = 1000;

    public Result<GpuSampler> Create(in SamplerDescription description)
    {
        VkFilter filter = description.Filter.ToVulkan();
        VkSamplerAddressMode wrap = description.Wrap.ToVulkan();
        VkSamplerCreateInfo createInfo = new()
        {
            magFilter = filter,
            minFilter = filter,
            mipmapMode =
                description.MipFilter == TextureFilter.Linear
                    ? VkSamplerMipmapMode.Linear
                    : VkSamplerMipmapMode.Nearest,
            addressModeU = wrap,
            addressModeV = wrap,
            addressModeW = wrap,
            anisotropyEnable = description.Anisotropy > 1,
            maxAnisotropy = Math.Clamp(description.Anisotropy, 1, 16),
            minLod = 0,
            maxLod = LodClampNone,
        };
        VkResult result = device.Api.vkCreateSampler(&createInfo, out VkSampler sampler);
        if (result != VkResult.Success)
            return Result.Failure($"Vulkan could not make a sampler: {result}.");

        if (!TryAdd(sampler, out uint id))
        {
            device.Api.vkDestroySampler(sampler);

            return Result.Failure($"the heap holds its {VulkanHeap.Samplers} samplers already.");
        }

        heap.WriteSampler(id, sampler);

        return Result.Success(new GpuSampler(id));
    }

    /// <summary>
    /// Frees each sampler that the heap still holds.
    /// </summary>
    /// <remarks>
    /// Call it only when the GPU is idle.
    /// </remarks>
    public void FreeAll()
    {
        foreach (VkSampler? sampler in Items)
        {
            device.Api.vkDestroySampler(sampler ?? VkSampler.Null);
        }
    }
}
