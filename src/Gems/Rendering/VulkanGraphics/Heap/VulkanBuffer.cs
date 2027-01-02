using Magic.Graphics.Api;
using Vortice.Vulkan;

namespace Magic.VulkanGraphics.Heap;

// A buffer as Vulkan holds it: its memory, mapped when the CPU may touch it.
internal sealed unsafe class VulkanBuffer
{
    public required VkBuffer Buffer { get; init; }

    // Its place in a block of the memory allocator, which holds its size and its memory.
    public required VmaAllocation_T* Allocation { get; init; }

    public required BufferDescription Description { get; init; }

    // Where the CPU reads or writes it; null for device memory.
    public byte* Mapped { get; init; }

    // What the last pass that used it used it as, which the next one's barrier moves from.
    public GpuAccess Access { get; set; }

    // What the last write to it was, which a read of another kind than the reads after that write waits for.
    public GpuAccess LastWrite { get; set; }
}
