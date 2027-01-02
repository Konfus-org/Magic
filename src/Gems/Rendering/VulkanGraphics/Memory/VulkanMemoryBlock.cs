namespace Magic.VulkanGraphics.Memory;

// One allocation of the memory allocator that transient textures share, each at its own offset.
internal sealed unsafe class VulkanMemoryBlock
{
    public required VmaAllocation_T* Allocation { get; init; }

    public required ulong Bytes { get; init; }

    // The memory type that the allocator put the block in.
    public required uint MemoryType { get; init; }
}
