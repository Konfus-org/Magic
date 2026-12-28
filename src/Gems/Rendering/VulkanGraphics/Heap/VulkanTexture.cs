using Magic.Graphics.Api;
using Vortice.Vulkan;

namespace Magic.VulkanGraphics.Heap;

/// <summary>
/// A texture as Vulkan holds it: the image, its views, and the access that each level was last used as.
/// </summary>
/// <remarks>
/// It has a view of the whole texture for sampling, and a view of each level when it is written or drawn into. The
/// layout of each level follows its access, and the barriers change it.
/// </remarks>
internal sealed unsafe class VulkanTexture
{
    public required VkImage Image { get; init; }

    /// <summary>
    /// Its place in a block of the memory allocator.
    /// </summary>
    /// <remarks>
    /// It is null for a window's image, whose memory is the swapchain's, and for a transient texture, whose memory is
    /// the transient block's.
    /// </remarks>
    public required VmaAllocation_T* Allocation { get; init; }

    public required TextureDescription Description { get; init; }

    /// <summary>
    /// Null for a texture only copied, which has no views.
    /// </summary>
    public VkImageView View { get; init; }

    /// <summary>
    /// A view of each level, for a texture that is written or drawn into; none for another texture.
    /// </summary>
    /// <remarks>
    /// The view of a texture of one level is <see cref="View"/>.
    /// </remarks>
    public required VkImageView[] LevelViews { get; init; }

    public required GpuAccess[] Accesses { get; init; }

    /// <summary>
    /// What a first use, from <see cref="GpuAccess.None"/>, waits for: the last uses of the transient textures that
    /// held the same memory earlier in the frame.
    /// </summary>
    /// <remarks>
    /// It is none for a texture that shares no memory.
    /// </remarks>
    public (VkPipelineStageFlags2 Stages, VkAccessFlags2 Access) AliasWait { get; set; } =
        (VkPipelineStageFlags2.TopOfPipe, VkAccessFlags2.None);

    public bool IsWindow { get; init; }
}
