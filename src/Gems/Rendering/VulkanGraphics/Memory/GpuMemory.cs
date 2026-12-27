namespace Magic.VulkanGraphics.Memory;

/// <summary>
/// The memory that the allocator holds, by the kind of heap, as <see cref="VulkanAllocator.GetMemory"/> gives it.
/// </summary>
/// <param name="DeviceBytes">The bytes of the blocks in device-local heaps: device memory, free space in the blocks
/// included.</param>
/// <param name="HostBytes">The bytes of the blocks in the other heaps: host memory.</param>
/// <param name="BlockCount">The count of blocks in all heaps. Each block is one <c>vkAllocateMemory</c> not yet
/// freed.</param>
/// <param name="DriverUsageBytes">
/// The device-local bytes that the process holds, as the driver says: the resources, the window's images and the
/// driver's own memory. Null when the device does not have <c>VK_EXT_memory_budget</c>.
/// </param>
/// <param name="DriverBudgetBytes">
/// The device-local bytes that the driver lets the process hold before it moves memory to host memory. Null when the
/// device does not have <c>VK_EXT_memory_budget</c>.
/// </param>
internal readonly record struct GpuMemory(
    long DeviceBytes,
    long HostBytes,
    int BlockCount,
    long? DriverUsageBytes,
    long? DriverBudgetBytes
);
