using Magic.Graphics.Api;
using Magic.Utils;
using Magic.VulkanGraphics.Device;
using Magic.VulkanGraphics.Memory;
using Vortice.Vulkan;
using static Magic.VulkanGraphics.Vma;
using static Magic.VulkanGraphics.VmaAllocationCreateFlagBits;
using static Magic.VulkanGraphics.VmaMemoryUsage;

namespace Magic.VulkanGraphics.Heap;

/// <summary>
/// Makes, holds and frees the buffers of the heap, by their heap ids.
/// </summary>
internal sealed unsafe class VulkanBuffers(VulkanDevice device, VulkanAllocator allocator, VulkanHeap heap)
    : Slots<VulkanBuffer>(VulkanHeap.Buffers)
{
    public Result<GpuBuffer> Create(in BufferDescription description)
    {
        if (description.Bytes <= 0)
            return Result.Failure($"a buffer of {description.Bytes} bytes cannot be made.");

        VkBufferCreateInfo createInfo = new()
        {
            size = (ulong)description.Bytes,
            usage = description.Usage.ToVulkan(),
            sharingMode = VkSharingMode.Exclusive,
        };
        // Host memory stays coherent, so nothing is flushed or invalidated. A readback prefers memory the CPU caches,
        // as the CPU reads it at random.
        bool isReadback = description.Usage.HasFlag(BufferUsages.Readback);
        bool isHost = isReadback || description.Usage.HasFlag(BufferUsages.Upload);
        VmaAllocationCreateFlagBits flags = 0;
        if (isReadback)
            flags = VMA_ALLOCATION_CREATE_HOST_ACCESS_RANDOM_BIT | VMA_ALLOCATION_CREATE_MAPPED_BIT;
        else if (isHost)
            flags = VMA_ALLOCATION_CREATE_HOST_ACCESS_SEQUENTIAL_WRITE_BIT | VMA_ALLOCATION_CREATE_MAPPED_BIT;

        VmaAllocationCreateInfo allocationInfo = new()
        {
            flags = (uint)flags,
            usage = VMA_MEMORY_USAGE_AUTO,
            requiredFlags = (uint)(isHost ? VkMemoryPropertyFlags.HostVisible | VkMemoryPropertyFlags.HostCoherent : 0),
            preferredFlags = (uint)(isReadback ? VkMemoryPropertyFlags.HostCached : 0),
        };
        VkBuffer buffer;
        VmaAllocation_T* allocation;
        VmaAllocationInfo info;
        VkResult result = vmaCreateBuffer(allocator.Handle, &createInfo, &allocationInfo, &buffer, &allocation, &info);
        if (result != VkResult.Success)
            return Result.Failure($"Vulkan could not make a buffer of {description.Bytes} bytes: {result}.");

        allocator.Name(allocation, description.Name);
        VulkanBuffer created = new()
        {
            Buffer = buffer,
            Allocation = allocation,
            Description = description,
            Mapped = (byte*)info.pMappedData,
        };
        if (!TryAdd(created, out uint id))
        {
            FreeBuffer(created);

            return Result.Failure($"the heap holds its {VulkanHeap.Buffers} buffers already.");
        }

        if (description.Usage.HasFlag(BufferUsages.Storage))
            heap.WriteBuffer(id, buffer, (ulong)description.Bytes);

        device.NameObject(VkObjectType.Buffer, buffer.Handle, description.Name);

        return Result.Success(new GpuBuffer(id));
    }

    /// <summary>
    /// Frees a buffer that no frame uses, and lets its id be taken again.
    /// </summary>
    /// <remarks>
    /// The buffer can still be in the heap under that id, such as a staging ring that grew. It leaves the heap now.
    /// </remarks>
    public void Free(uint id, VulkanBuffer buffer)
    {
        if (ReferenceEquals(this[id], buffer))
            Remove(id);

        FreeBuffer(buffer);
        Release(id);
    }

    /// <summary>
    /// Frees each buffer that the heap still holds.
    /// </summary>
    /// <remarks>
    /// Call it only when the GPU is idle.
    /// </remarks>
    public void FreeAll()
    {
        foreach (VulkanBuffer buffer in Items)
        {
            FreeBuffer(buffer);
        }
    }

    private void FreeBuffer(VulkanBuffer buffer) =>
        vmaDestroyBuffer(allocator.Handle, buffer.Buffer, buffer.Allocation);
}
