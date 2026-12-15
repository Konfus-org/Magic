namespace Magic.VulkanGraphics.Memory;

/// <summary>
/// One allocation of the memory allocator that transient textures share, each at its own offset.
/// </summary>
internal sealed unsafe class VulkanMemoryBlock
{
    public required VmaAllocation_T* Allocation { get; init; }

    public required ulong Bytes { get; init; }

    /// <summary>
    /// The memory type that the allocator put the block in.
    /// </summary>
    public required uint MemoryType { get; init; }
}
