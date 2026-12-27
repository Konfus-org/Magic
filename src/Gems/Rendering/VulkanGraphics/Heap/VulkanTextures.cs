using Magic.Graphics.Api;
using Magic.Utils;
using Magic.VulkanGraphics.Device;
using Magic.VulkanGraphics.Memory;
using Vortice.Vulkan;
using static Magic.VulkanGraphics.Vma;
using static Magic.VulkanGraphics.VmaMemoryUsage;

namespace Magic.VulkanGraphics.Heap;

/// <summary>
/// Makes, holds and frees the textures of the heap, by their heap ids.
/// </summary>
internal sealed unsafe class VulkanTextures(VulkanDevice device, VulkanAllocator allocator, VulkanHeap heap)
    : Slots<VulkanTexture>(VulkanHeap.MaxTextures)
{
    public Result<GpuTexture> Create(in TextureDescription description)
    {
        if (description.Width <= 0 || description.Height <= 0 || description.LevelCount <= 0)
            return Result.Failure(
                $"its size is {description.Width} by {description.Height}, with {description.LevelCount} levels."
            );

        if (description.LevelCount > VulkanHeap.LevelsPerTexture)
            return Result.Failure($"a texture has at most {VulkanHeap.LevelsPerTexture} levels.");

        VkImageCreateInfo createInfo = CreateImageInfo(description);
        VmaAllocationCreateInfo allocationInfo = new() { usage = VMA_MEMORY_USAGE_AUTO };
        VkImage image;
        VmaAllocation_T* allocation;
        VkResult result = vmaCreateImage(allocator.Handle, &createInfo, &allocationInfo, &image, &allocation, null);
        if (result != VkResult.Success)
            return Result.Failure($"Vulkan did not make the texture {description.Name}: {result}.");

        allocator.Name(allocation, description.Name);
        Result<VulkanTexture> created = AddViews(image, allocation, description);
        if (!created.Ok)
            return Result.Failure(created.Error);

        if (!TryAdd(created.Value, out uint id))
        {
            FreeImage(created.Value);

            return Result.Failure($"the heap holds its {VulkanHeap.MaxTextures} textures already.");
        }

        heap.WriteTexture(id, description, created.Value.View, created.Value.LevelViews);
        device.NameObject(VkObjectType.Image, created.Value.Image.Handle, description.Name);

        return Result.Success(new GpuTexture(id));
    }

    /// <summary>
    /// Adds a window's image as a texture of the heap, which is drawn into and copied to, but never sampled.
    /// </summary>
    public Result<GpuTexture> AddWindowTexture(VkImage image, in TextureDescription description)
    {
        Result<VkImageView> view = CreateView(image, description, 0, description.LevelCount);
        if (!view.Ok)
            return Result.Failure(view.Error);

        VulkanTexture texture = new()
        {
            Image = image,
            Allocation = null,
            Description = description,
            View = view.Value,
            LevelViews = [view.Value],
            Accesses = [GpuAccess.None],
            IsWindow = true,
        };
        if (!TryAdd(texture, out uint id))
        {
            FreeImage(texture);

            return Result.Failure($"the heap holds its {VulkanHeap.MaxTextures} textures already.");
        }

        return Result.Success(new GpuTexture(id));
    }

    /// <summary>
    /// Gets the memory that a texture of <paramref name="description"/> needs, with no image made.
    /// </summary>
    public VkMemoryRequirements GetImageRequirements(in TextureDescription description)
    {
        VkImageCreateInfo createInfo = CreateImageInfo(description);
        VkDeviceImageMemoryRequirements info = new() { pCreateInfo = &createInfo };
        VkMemoryRequirements2 requirements = new();
        device.Api.vkGetDeviceImageMemoryRequirements(&info, &requirements);

        return requirements.memoryRequirements;
    }

    /// <summary>
    /// Makes a texture of <paramref name="description"/> in <paramref name="block"/> at <paramref name="offset"/>, with
    /// its views.
    /// </summary>
    /// <remarks>
    /// The block keeps the memory, so the texture frees only its image and views.
    /// </remarks>
    public Result<VulkanTexture> CreateAliasing(
        VulkanMemoryBlock block,
        ulong offset,
        in TextureDescription description
    )
    {
        VkImageCreateInfo createInfo = CreateImageInfo(description);
        VkImage image;
        VkResult result = vmaCreateAliasingImage2(allocator.Handle, block.Allocation, offset, &createInfo, &image);
        if (result != VkResult.Success)
            return Result.Failure($"Vulkan did not place the texture {description.Name}: {result}.");

        device.NameObject(VkObjectType.Image, image.Handle, description.Name);

        return AddViews(image, null, description);
    }

    /// <summary>
    /// Frees a texture that no frame uses, and lets its id be taken again.
    /// </summary>
    public void Free(uint id, VulkanTexture texture)
    {
        FreeImage(texture);
        Release(id);
    }

    /// <summary>
    /// Frees the image and the views of a texture at once, and leaves its id as it is.
    /// </summary>
    /// <remarks>
    /// Call it only for a texture that no frame in flight uses.
    /// </remarks>
    public void FreeImage(VulkanTexture texture)
    {
        foreach (VkImageView view in texture.LevelViews)
        {
            if (view != texture.View)
                device.Api.vkDestroyImageView(view);
        }

        if (texture.View.IsNotNull)
            device.Api.vkDestroyImageView(texture.View);

        if (texture.IsWindow)
            return;

        // A transient texture's memory is its block's, which frees it.
        if (texture.Allocation is null)
            device.Api.vkDestroyImage(texture.Image);
        else
            vmaDestroyImage(allocator.Handle, texture.Image, texture.Allocation);
    }

    /// <summary>
    /// Frees each texture that the heap still holds.
    /// </summary>
    /// <remarks>
    /// Call it only when the GPU is idle.
    /// </remarks>
    public void FreeAll()
    {
        foreach (VulkanTexture texture in Items)
        {
            FreeImage(texture);
        }
    }

    private static VkImageCreateInfo CreateImageInfo(in TextureDescription description) =>
        new()
        {
            imageType = description.Kind.ToImageType(),
            format = description.Format.ToVulkan(),
            extent = new VkExtent3D(
                (uint)description.Width,
                (uint)description.Height,
                (uint)(description.Kind == TextureKind.Texture3D ? description.Depth : 1)
            ),
            mipLevels = (uint)description.LevelCount,
            arrayLayers = 1,
            samples = VkSampleCountFlags.Count1,
            tiling = VkImageTiling.Optimal,
            usage = description.Usage.ToVulkan(),
            sharingMode = VkSharingMode.Exclusive,
            initialLayout = VkImageLayout.Undefined,
        };

    // A view that fails frees the image.
    private Result<VulkanTexture> AddViews(
        VkImage image,
        VmaAllocation_T* allocation,
        in TextureDescription description
    )
    {
        // A texture only copied to and from has no view to make: Vulkan refuses one, and nothing reads it through one.
        bool isViewed =
            (
                description.Usage
                & (
                    TextureUsages.Sampled
                    | TextureUsages.Storage
                    | TextureUsages.ColorTarget
                    | TextureUsages.DepthTarget
                )
            ) != 0;
        // Only a texture that is written or drawn into is used one level at a time. A texture of one level uses its
        // whole view as the view of that level.
        bool hasLevelViews =
            (description.Usage & (TextureUsages.Storage | TextureUsages.ColorTarget | TextureUsages.DepthTarget)) != 0;
        VkImageView view = VkImageView.Null;
        VkImageView[] levelViews = new VkImageView[hasLevelViews ? description.LevelCount : 0];
        string? error = null;
        if (isViewed)
        {
            Result<VkImageView> whole = CreateView(image, description, 0, description.LevelCount);
            if (whole.Ok)
                view = whole.Value;
            else
                error = whole.Error;
        }

        for (int level = 0; error is null && level < levelViews.Length; level++)
        {
            Result<VkImageView> levelView =
                description.LevelCount == 1 ? Result.Success(view) : CreateView(image, description, level, 1);
            if (levelView.Ok)
                levelViews[level] = levelView.Value;
            else
                error = levelView.Error;
        }

        VulkanTexture texture = new()
        {
            Image = image,
            Allocation = allocation,
            Description = description,
            View = view,
            LevelViews = levelViews,
            Accesses = new GpuAccess[description.LevelCount],
        };
        if (error is null)
            return Result.Success(texture);

        // A view that fails frees the texture with the views made so far; a null one is nothing to Vulkan.
        FreeImage(texture);

        return Result.Failure(error);
    }

    // The whole texture for sampling, or one level for writing and drawing into.
    private Result<VkImageView> CreateView(VkImage image, in TextureDescription description, int firstLevel, int levels)
    {
        VkImageViewCreateInfo createInfo = new()
        {
            image = image,
            viewType = description.Kind.ToViewType(),
            format = description.Format.ToVulkan(),
            components = VkComponentMapping.Identity,
            subresourceRange = new VkImageSubresourceRange(
                description.Format.ToAspect(),
                (uint)firstLevel,
                (uint)levels,
                0,
                1
            ),
        };
        VkResult result = device.Api.vkCreateImageView(&createInfo, out VkImageView view);

        return result == VkResult.Success
            ? Result.Success(view)
            : Result.Failure($"Vulkan did not make a view of the texture {description.Name}: {result}.");
    }
}
