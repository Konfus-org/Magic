using System.Diagnostics.Metrics;
using Magic.Debugging;
using Magic.Utils;
using Magic.VulkanGraphics.Device;
using Magic.VulkanGraphics.Heap;
using Vortice.Vulkan;

namespace Magic.VulkanGraphics.Frames;

/// <summary>
/// Holds what one frame in flight owns: its commands, its fence, its timestamps, its staging ring and its trash.
/// </summary>
internal sealed unsafe class VulkanFrame : Disposable
{
    public VulkanFrame(
        VulkanDevice device,
        VulkanBuffers buffers,
        int index,
        Histogram<double> frameDuration,
        Histogram<double> passDuration,
        TimeProvider time,
        Log log
    )
    {
        Index = index;
        device
            .Api.vkCreateCommandPool(VkCommandPoolCreateFlags.Transient, device.QueueFamily, out VkCommandPool pool)
            .ThrowIfFailed("a frame's command pool");
        Pool = pool;
        Track(() => device.Api.vkDestroyCommandPool(Pool));
        VkCommandBufferAllocateInfo allocateInfo = new()
        {
            commandPool = pool,
            level = VkCommandBufferLevel.Primary,
            commandBufferCount = 1,
        };
        VkCommandBuffer commandBuffer;
        device.Api.vkAllocateCommandBuffers(&allocateInfo, &commandBuffer).ThrowIfFailed("a frame's command buffer");
        CommandBuffer = commandBuffer;
        device.Api.vkCreateFence(VkFenceCreateFlags.Signaled, out VkFence fence).ThrowIfFailed("a frame's fence");
        Fence = fence;
        Track(() => device.Api.vkDestroyFence(Fence));
        device.Api.vkCreateSemaphore(out VkSemaphore acquired).ThrowIfFailed("a frame's semaphore");
        Acquired = acquired;
        Track(() => device.Api.vkDestroySemaphore(Acquired));
        Timestamps = new VulkanTimestamps(device, frameDuration, passDuration, log);
        Track(Timestamps);
        Staging = new VulkanStaging(buffers, device.Limits.UploadAlignment, index, time);
    }

    /// <summary>
    /// Which of the frames in flight it is, from 0.
    /// </summary>
    public int Index { get; }

    public VkCommandPool Pool { get; }

    public VkCommandBuffer CommandBuffer { get; }

    public VkFence Fence { get; }

    /// <summary>
    /// Signaled when the window's image is the frame's to draw into.
    /// </summary>
    public VkSemaphore Acquired { get; }

    public VulkanTimestamps Timestamps { get; }

    /// <summary>
    /// The memory that the CPU fills and the frame's copies read.
    /// </summary>
    public VulkanStaging Staging { get; }

    /// <summary>
    /// The submission the GPU may still be running; 0 when none.
    /// </summary>
    public ulong Serial { get; set; }

    /// <summary>
    /// Resources destroyed while the frame recorded, to free once it has run.
    /// </summary>
    public List<Trash> Trash { get; } = [];
}
