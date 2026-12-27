using System.Diagnostics.Metrics;
using Magic.Utils;
using Magic.VulkanGraphics.Device;
using Magic.VulkanGraphics.Memory;
using Magic.VulkanGraphics.Pipelines;

namespace Magic.VulkanGraphics.Heap;

/// <summary>
/// Holds the resources of the heap by their kind, and frees what the frames threw away.
/// </summary>
/// <remarks>
/// A destroyed resource goes to the frame's trash, and is freed after the frames in flight are done with it. Its id
/// waits as long.
/// </remarks>
internal sealed class VulkanResources : Disposable
{
    public VulkanResources(VulkanDevice device, VulkanHeap heap, Meter meter, TimeProvider time)
    {
        Allocator = new VulkanAllocator(device);
        Track(Allocator);
        Buffers = new VulkanBuffers(device, Allocator, heap);
        Textures = new VulkanTextures(device, Allocator, heap);
        Samplers = new VulkanSamplers(device, heap);
        Pipelines = new VulkanPipelines(device, heap, meter, time);
    }

    public VulkanAllocator Allocator { get; }

    public VulkanBuffers Buffers { get; }

    public VulkanTextures Textures { get; }

    public VulkanSamplers Samplers { get; }

    public VulkanPipelines Pipelines { get; }

    /// <summary>
    /// Frees what a frame threw away after no frame uses it, and lets its id be taken again.
    /// </summary>
    public void Free(Trash trash)
    {
        switch (trash.Resource)
        {
            case VulkanBuffer buffer:
                Buffers.Free(trash.Id, buffer);

                break;
            case VulkanTexture texture:
                Textures.Free(trash.Id, texture);

                break;
            case VulkanPipeline pipeline:
                Pipelines.Free(pipeline);

                break;
            default:
                throw new ArgumentException($"{trash.Resource} is not a resource of the heap.", nameof(trash));
        }
    }

    // Not tracked: buffers, textures, samplers, then pipelines. The allocator, which is tracked, goes after them.
    protected override void OnDispose()
    {
        // Every resource still alive, whatever frame used it: the device is idle by now.
        Buffers.FreeAll();
        Textures.FreeAll();
        Samplers.FreeAll();
        Pipelines.FreeAll();
    }
}
