namespace Magic.VulkanGraphics.Memory;

// The memory that the allocator holds, by the kind of heap, as VulkanAllocator.GetMemory gives it.
// - DeviceBytes: the bytes of the blocks in device-local heaps, free space in the blocks included.
// - HostBytes: the bytes of the blocks in the other heaps.
// - BlockCount: the count of blocks in all heaps. Each block is one vkAllocateMemory not yet freed.
// - DriverUsageBytes: the device-local bytes that the process holds, as the driver says: the resources, the window's
//   images and the driver's own memory. Null when the device does not have VK_EXT_memory_budget.
// - DriverBudgetBytes: the device-local bytes that the driver lets the process hold before it moves memory to host
//   memory. Null when the device does not have VK_EXT_memory_budget.
internal readonly record struct GpuMemory(
    long DeviceBytes,
    long HostBytes,
    int BlockCount,
    long? DriverUsageBytes,
    long? DriverBudgetBytes
);
