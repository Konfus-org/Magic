using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Magic.Utils;
using Magic.VulkanGraphics.Device;
using Vortice.Vulkan;
using static Magic.VulkanGraphics.Vma;
using static Magic.VulkanGraphics.VmaAllocationCreateFlagBits;
using static Magic.VulkanGraphics.VmaAllocatorCreateFlagBits;
using static Magic.VulkanGraphics.VmaMemoryUsage;
using static Vortice.Vulkan.Vulkan;

namespace Magic.VulkanGraphics.Memory;

/// <summary>
/// Gives the memory of each buffer and texture, and tells how much memory the resources hold.
/// </summary>
/// <remarks>
/// The memory comes from AMD's Vulkan Memory Allocator: a TLSF allocator over large blocks of each memory type. It
/// gives an empty block back to the driver, but keeps one of each type.
/// </remarks>
internal sealed unsafe class VulkanAllocator : Disposable
{
    private readonly VulkanDevice _device;

    // The count of FetchBudget calls, which the allocator takes as its frame index.
    private uint _budgetFetches;

    public VulkanAllocator(VulkanDevice device)
    {
        _device = device;
        VmaVulkanFunctions functions = new()
        {
            vkGetInstanceProcAddr = vkGetInstanceProcAddr_ptr,
            vkGetDeviceProcAddr = vkGetInstanceProcAddr(device.Instance, "vkGetDeviceProcAddr"u8).Value,
        };
        // The driver's budget is the one usage that counts the driver's own memory.
        VmaAllocatorCreateFlagBits flags = device.HasMemoryBudget ? VMA_ALLOCATOR_CREATE_EXT_MEMORY_BUDGET_BIT : 0;
        VmaAllocatorCreateInfo createInfo = new()
        {
            flags = (uint)flags,
            physicalDevice = device.PhysicalDevice,
            device = device.Device,
            pVulkanFunctions = &functions,
            instance = device.Instance,
            vulkanApiVersion = VkVersion.Version_1_3,
            // Smaller than VMA's 256 MiB, so the free space of a block and the empty block it keeps hold less memory.
            preferredLargeHeapBlockSize = 64 * 1024 * 1024,
        };
        VmaAllocator_T* allocator;
        vmaCreateAllocator(&createInfo, &allocator).ThrowIfFailed("the memory allocator");
        Handle = allocator;
        Track(() => vmaDestroyAllocator(Handle));
    }

    /// <summary>
    /// The allocator, as the calls that make and free a buffer or an image take it.
    /// </summary>
    public VmaAllocator_T* Handle { get; }

    /// <summary>
    /// Gets the memory that the allocator holds now, by the kind of heap that it is in.
    /// </summary>
    /// <remarks>
    /// A heap with <c>VK_MEMORY_HEAP_DEVICE_LOCAL_BIT</c> is VRAM. The other heaps are system RAM that the GPU can
    /// read, such as host staging. On most GPUs with unified memory, each heap is device-local. Thus all of their
    /// memory is VRAM, and the host bytes are 0. Some, such as AMD's APUs, also have a heap of system RAM. The
    /// driver's usage and budget are there only when the device has <c>VK_EXT_memory_budget</c>. They are from the
    /// last <see cref="FetchBudget"/>, plus the allocator's changes since then.
    /// </remarks>
    public GpuMemory GetMemory()
    {
        VmaBudget* budgets = stackalloc VmaBudget[(int)VK_MAX_MEMORY_HEAPS];
        vmaGetHeapBudgets(Handle, budgets);
        long deviceBytes = 0;
        long hostBytes = 0;
        int blocks = 0;
        long driverUsage = 0;
        long driverBudget = 0;
        for (int i = 0; i < _device.Memory.memoryHeapCount; i++)
        {
            long blockBytes = (long)budgets[i].statistics.blockBytes;
            blocks += (int)budgets[i].statistics.blockCount;
            if (_device.Memory.memoryHeaps[i].flags.HasFlag(VkMemoryHeapFlags.DeviceLocal))
            {
                deviceBytes += blockBytes;
                driverUsage += (long)budgets[i].usage;
                driverBudget += (long)budgets[i].budget;
            }
            else
                hostBytes += blockBytes;
        }

        bool hasDriver = _device.HasMemoryBudget;

        return new GpuMemory(
            deviceBytes,
            hostBytes,
            blocks,
            hasDriver ? driverUsage : null,
            hasDriver ? driverBudget : null
        );
    }

    /// <summary>
    /// Asks the driver again for the usage and the budget of each heap, which <see cref="GetMemory"/> gives.
    /// </summary>
    /// <remarks>
    /// Without it, the allocator asks the driver again only when it is next asked after 30 allocations and frees. It
    /// is one driver call. It does nothing when the device does not have <c>VK_EXT_memory_budget</c>.
    /// </remarks>
    public void FetchBudget()
    {
        if (_device.HasMemoryBudget)
            vmaSetCurrentFrameIndex(Handle, ++_budgetFetches);
    }

    /// <summary>
    /// Gets the bytes that the resources of each name hold, from the allocator's map of its blocks.
    /// </summary>
    /// <remarks>It walks every allocation, so a query calls it, never a frame.</remarks>
    public Dictionary<string, long> GetMemoryByName()
    {
        byte* map;
        vmaBuildStatsString(Handle, &map, 1);
        try
        {
            // Each allocation in the map is an object whose Size comes before its Name. A free range has no name.
            Dictionary<string, long> bytesByName = [];
            Utf8JsonReader reader = new(MemoryMarshal.CreateReadOnlySpanFromNullTerminated(map));
            long size = 0;
            while (reader.Read())
            {
                if (reader.TokenType != JsonTokenType.PropertyName)
                    continue;

                if (reader.ValueTextEquals("Size"u8))
                {
                    reader.Read();
                    size = reader.GetInt64();
                }
                else if (reader.ValueTextEquals("Name"u8))
                {
                    reader.Read();
                    CollectionsMarshal.GetValueRefOrAddDefault(
                        bytesByName,
                        reader.GetString() ?? string.Empty,
                        out _
                    ) += size;
                }
            }

            return bytesByName;
        }
        finally
        {
            vmaFreeStatsString(Handle, map);
        }
    }

    /// <summary>
    /// Names <paramref name="allocation"/>, so that the allocator's statistics tell what holds the memory.
    /// </summary>
    public void Name(VmaAllocation_T* allocation, string name)
    {
        fixed (byte* pointer = Encoding.UTF8.GetBytes(name + "\0"))
        {
            vmaSetAllocationName(Handle, allocation, pointer);
        }
    }

    /// <summary>
    /// Allocates one block of device memory that meets <paramref name="requirements"/>, in an allocation of its own,
    /// for textures that share it.
    /// </summary>
    public Result<VulkanMemoryBlock> AllocateBlock(in VkMemoryRequirements requirements, string name)
    {
        // VMA's AUTO usages need the create info of a buffer or an image, which memory alone does not have: the block
        // asks for device-local memory by its flags.
        VmaAllocationCreateInfo allocationInfo = new()
        {
            usage = VMA_MEMORY_USAGE_UNKNOWN,
            requiredFlags = (uint)VkMemoryPropertyFlags.DeviceLocal,
            flags = (uint)VMA_ALLOCATION_CREATE_DEDICATED_MEMORY_BIT,
        };
        VkMemoryRequirements asked = requirements;
        VmaAllocation_T* allocation;
        VmaAllocationInfo info;
        VkResult result = vmaAllocateMemory(Handle, &asked, &allocationInfo, &allocation, &info);
        if (result != VkResult.Success)
            return Result.Failure($"Vulkan could not allocate {requirements.size} bytes for {name}: {result}.");

        Name(allocation, name);

        return Result.Success(
            new VulkanMemoryBlock
            {
                Allocation = allocation,
                Bytes = requirements.size,
                MemoryType = info.memoryType,
            }
        );
    }

    /// <summary>
    /// Frees a block of memory at once.
    /// </summary>
    /// <remarks>
    /// Call it only for a block that no frame in flight uses, such as when the GPU is idle.
    /// </remarks>
    public void FreeBlock(VulkanMemoryBlock block) => vmaFreeMemory(Handle, block.Allocation);
}
