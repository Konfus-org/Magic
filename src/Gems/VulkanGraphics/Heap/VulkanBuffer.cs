using Magic.Graphics.Api;
using Vortice.Vulkan;

namespace Magic.VulkanGraphics.Heap;

/// <summary>
/// A buffer as Vulkan holds it: its memory, mapped when the CPU may touch it.
/// </summary>
internal sealed unsafe class VulkanBuffer
{
    public required VkBuffer Buffer { get; init; }

    /// <summary>
    /// Its place in a block of the memory allocator, which holds its size and its memory.
    /// </summary>
    public required VmaAllocation_T* Allocation { get; init; }

    public required BufferDescription Description { get; init; }

    /// <summary>
    /// Where the CPU reads or writes it; null for device memory.
    /// </summary>
    public byte* Mapped { get; init; }

    /// <summary>
    /// What the last pass that used it used it as, which the next one's barrier moves from.
    /// </summary>
    public GpuAccess Access { get; set; }

    /// <summary>
    /// What the last write to it was, which a read of another kind than the reads after that write waits for.
    /// </summary>
    public GpuAccess LastWrite { get; set; }
}
