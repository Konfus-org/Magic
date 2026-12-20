using Magic.Debugging;
using Magic.Graphics.Api;
using Magic.Platform;
using Magic.Utils;
using Magic.VulkanGraphics.Device;
using Magic.VulkanGraphics.Heap;
using Vortice.Vulkan;

namespace Magic.VulkanGraphics.Output;

/// <summary>
/// The window's images, each a texture of the heap while it lasts.
/// </summary>
/// <remarks>
/// They are made for the window's size and the vsync setting, and made again when either changes or the surface says
/// they are out of date. A frame takes an image with <see cref="Acquire"/> and gives it back with
/// <see cref="Present"/>.
/// </remarks>
internal sealed unsafe class VulkanSwapchain : Disposable
{
    /// <summary>
    /// How the window's images are used: drawn into, copied into by the output, and copied from by a screenshot. A
    /// surface must allow only the first, so a GPU whose surface does not allow each is not picked.
    /// </summary>
    public const VkImageUsageFlags ImageUsage =
        VkImageUsageFlags.ColorAttachment | VkImageUsageFlags.TransferDst | VkImageUsageFlags.TransferSrc;

    /// <summary>
    /// How the window's images blend with what is behind the window, most wanted first: the image is opaque, else the
    /// window system decides, else the image's alpha blends it. Each surface has at least one.
    /// </summary>
    private static readonly VkCompositeAlphaFlagsKHR[] _compositeAlphas =
    [
        VkCompositeAlphaFlagsKHR.Opaque,
        VkCompositeAlphaFlagsKHR.Inherit,
        VkCompositeAlphaFlagsKHR.PreMultiplied,
        VkCompositeAlphaFlagsKHR.PostMultiplied,
    ];

    /// <summary>
    /// How frames reach the window without waiting for the display, most wanted first: immediate, which can tear, else
    /// mailbox, which never tears but which some drivers hold to the display's rate, as NVIDIA's does on a laptop panel
    /// another GPU drives.
    /// </summary>
    private static readonly VkPresentModeKHR[] _unsyncedModes = [VkPresentModeKHR.Immediate, VkPresentModeKHR.Mailbox];

    private readonly VulkanDevice _device;

    private readonly VulkanTextures _textures;

    private readonly IWindow _window;

    private VkSwapchainKHR _swapchain = VkSwapchainKHR.Null;

    // The window's images, as textures of the heap.
    private GpuTexture[] _targets = [];

    private VkSemaphore[] _rendered = [];

    private int _width;

    private int _height;

    private bool _isVSyncOn;

    private int _acquired = -1;

    public VulkanSwapchain(VulkanDevice device, VulkanTextures textures, IWindow window)
    {
        _device = device;
        _textures = textures;
        _window = window;
        Track(Destroy);
    }

    /// <summary>
    /// Signalled when the current image is drawn, which presenting waits for.
    /// </summary>
    public VkSemaphore Rendered => _acquired < 0 ? VkSemaphore.Null : _rendered[_acquired];

    /// <summary>
    /// Takes the next image for a frame, remaking the images first when the window or <paramref name="isVSyncOn"/>
    /// changed; none when the window is too small to draw into, or the surface gave none.
    /// </summary>
    public GpuTexture Acquire(VkSemaphore acquired, bool isVSyncOn)
    {
        _acquired = -1;
        if (_window.Width != _width || _window.Height != _height || isVSyncOn != _isVSyncOn || _swapchain.IsNull)
        {
            _isVSyncOn = isVSyncOn;
            Recreate();
        }

        if (_swapchain.IsNull)
            return GpuTexture.None;

        uint index;
        VkResult result = _device.Api.vkAcquireNextImageKHR(_swapchain, ulong.MaxValue, acquired, VkFence.Null, &index);
        if (result == VkResult.ErrorOutOfDateKHR)
        {
            Recreate();
            if (_swapchain.IsNull)
                return GpuTexture.None;

            result = _device.Api.vkAcquireNextImageKHR(_swapchain, ulong.MaxValue, acquired, VkFence.Null, &index);
        }

        if (result is not (VkResult.Success or VkResult.SuboptimalKHR))
        {
            Log.Warn($"The window gave no image to draw into: {result}.");

            return GpuTexture.None;
        }

        _acquired = (int)index;
        // What the image held is gone with the last present: it is drawn into from nothing.
        if (_textures[_targets[_acquired].Id] is { } texture)
            texture.Accesses[0] = GpuAccess.None;

        return _targets[_acquired];
    }

    /// <summary>
    /// Shows the acquired image once <see cref="Rendered"/> is signalled.
    /// </summary>
    public void Present()
    {
        if (_acquired < 0)
            return;

        VkResult result = _device.Api.vkQueuePresentKHR(_device.Queue, Rendered, _swapchain, (uint)_acquired);
        _acquired = -1;
        if (result is VkResult.ErrorOutOfDateKHR or VkResult.SuboptimalKHR)
            _width = -1;
        else if (result != VkResult.Success)
            Log.Warn($"The window did not take its image: {result}.");
    }

    /// <summary>
    /// Gives up the acquired image without showing it, for a frame that did not draw it.
    /// </summary>
    /// <remarks>
    /// The window holds no more than a few images out at a time, so the images are made again at the next
    /// <see cref="Acquire"/>, which takes the given-up image back.
    /// </remarks>
    public void GiveUp()
    {
        _acquired = -1;
        _width = -1;
    }

    private void Destroy()
    {
        FreeImages();
        if (_swapchain.IsNotNull)
            _device.Api.vkDestroySwapchainKHR(_swapchain);

        _swapchain = VkSwapchainKHR.Null;
    }

    /// <summary>
    /// Waits until the GPU is idle, then frees the textures and semaphores of the images. The swapchain stays.
    /// </summary>
    private void FreeImages()
    {
        if (_swapchain.IsNull)
            return;

        _device.WaitIdle();
        foreach (GpuTexture target in _targets)
        {
            if (_textures.Remove(target.Id) is { } removed)
                _textures.Free(target.Id, removed);
        }

        foreach (VkSemaphore semaphore in _rendered)
        {
            _device.Api.vkDestroySemaphore(semaphore);
        }

        _targets = [];
        _rendered = [];
    }

    /// <summary>
    /// Makes the images again, from the swapchain before them, which is destroyed after, whether they are made or not.
    /// </summary>
    /// <remarks>
    /// The window then goes from the old images to the new ones with no gap, and the driver can use the memory of the
    /// old images again.
    /// </remarks>
    private void Recreate()
    {
        VkSwapchainKHR old = _swapchain;
        FreeImages();
        _swapchain = VkSwapchainKHR.Null;
        Create(old);
        if (old.IsNotNull)
            _device.Api.vkDestroySwapchainKHR(old);
    }

    private void Create(VkSwapchainKHR old)
    {
        _width = _window.Width;
        _height = _window.Height;
        VkSurfaceKHR surface = _device.Surface;
        VkResult result = _device.InstanceApi.vkGetPhysicalDeviceSurfaceCapabilitiesKHR(
            _device.PhysicalDevice,
            surface,
            out VkSurfaceCapabilitiesKHR capabilities
        );
        if (result != VkResult.Success)
        {
            Log.Error($"The window's surface did not give its limits: {result}.");

            return;
        }

        uint width =
            capabilities.currentExtent.width == uint.MaxValue
                ? (uint)
                    Math.Clamp(_width, (int)capabilities.minImageExtent.width, (int)capabilities.maxImageExtent.width)
                : capabilities.currentExtent.width;
        uint height =
            capabilities.currentExtent.height == uint.MaxValue
                ? (uint)
                    Math.Clamp(
                        _height,
                        (int)capabilities.minImageExtent.height,
                        (int)capabilities.maxImageExtent.height
                    )
                : capabilities.currentExtent.height;
        if (width == 0 || height == 0)
            return;

        VkSurfaceFormatKHR format = PickFormat(surface);
        result = _device.InstanceApi.vkGetPhysicalDeviceSurfacePresentModesKHR(
            _device.PhysicalDevice,
            surface,
            out uint modeCount
        );
        VkPresentModeKHR[] modes = new VkPresentModeKHR[modeCount];
        if (result == VkResult.Success)
            result = _device.InstanceApi.vkGetPhysicalDeviceSurfacePresentModesKHR(
                _device.PhysicalDevice,
                surface,
                modes
            );

        // Without the list, the window has FIFO, which each surface has.
        if (result != VkResult.Success)
        {
            Log.Warn($"The window's surface did not give its present modes: {result}.");
            modes = [];
        }

        // Each image is as big as the window, so there are as few as the surface takes: two at least, one drawn while
        // the other is shown, and one more for mailbox to queue a drawn image while one is shown.
        VkPresentModeKHR presentMode = PickPresentMode(modes);
        uint queued = presentMode == VkPresentModeKHR.Mailbox ? 1u : 0u;
        uint count = Math.Max(capabilities.minImageCount + queued, 2);
        if (capabilities.maxImageCount > 0)
            count = Math.Min(count, capabilities.maxImageCount);

        VkSwapchainCreateInfoKHR createInfo = new()
        {
            surface = surface,
            minImageCount = count,
            imageFormat = format.format,
            imageColorSpace = format.colorSpace,
            imageExtent = new VkExtent2D(width, height),
            imageArrayLayers = 1,
            imageUsage = ImageUsage,
            imageSharingMode = VkSharingMode.Exclusive,
            preTransform = capabilities.currentTransform,
            compositeAlpha = Array.Find(_compositeAlphas, alpha => capabilities.supportedCompositeAlpha.HasFlag(alpha)),
            presentMode = presentMode,
            clipped = true,
            oldSwapchain = old,
        };
        // The driver must not own the display, even when the window fills it: the NVIDIA driver then crashes in
        // vkDestroyDevice at exit.
        VkSurfaceFullScreenExclusiveInfoEXT notExclusive = new()
        {
            fullScreenExclusive = VkFullScreenExclusiveEXT.Disallowed,
        };
        if (_device.HasFullScreenExclusive)
            createInfo.pNext = &notExclusive;

        result = _device.Api.vkCreateSwapchainKHR(&createInfo, out VkSwapchainKHR swapchain);
        if (result != VkResult.Success)
        {
            Log.Error($"The window's images could not be made: {result}.");

            return;
        }

        _swapchain = swapchain;
        result = _device.Api.vkGetSwapchainImagesKHR(_swapchain, out uint imageCount);
        VkImage[] images = new VkImage[imageCount];
        if (result == VkResult.Success)
            result = _device.Api.vkGetSwapchainImagesKHR(_swapchain, images);

        if (result != VkResult.Success)
        {
            Log.Error($"The window did not give its images: {result}.");
            Destroy();

            return;
        }

        Log.Info($"Window images: {imageCount} of {width}x{height}, {presentMode} of {string.Join(", ", modes)}.");
        _targets = new GpuTexture[imageCount];
        _rendered = new VkSemaphore[imageCount];
        TextureDescription description = new(
            new ResourceHandle<GpuTexture>("Window"),
            (int)width,
            (int)height,
            format.format.ToGpu(),
            TextureUsages.ColorTarget | TextureUsages.CopyDestination | TextureUsages.CopySource
        );
        for (int i = 0; i < imageCount; i++)
        {
            Result<GpuTexture> texture = _textures.AddWindowTexture(images[i], description);

            if (!texture.Ok)
            {
                Log.Error($"The window's image {i} has no place in the heap: {texture.Error}");
                Destroy();

                return;
            }

            _targets[i] = texture.Value;
            result = _device.Api.vkCreateSemaphore(out _rendered[i]);
            if (result != VkResult.Success)
            {
                Log.Error($"The window's image {i} has no semaphore: {result}.");
                Destroy();

                return;
            }
        }
    }

    /// <summary>
    /// Picks an sRGB 8-bit format that the surface has, else its first format.
    /// </summary>
    private VkSurfaceFormatKHR PickFormat(VkSurfaceKHR surface)
    {
        VkResult result = _device.InstanceApi.vkGetPhysicalDeviceSurfaceFormatsKHR(
            _device.PhysicalDevice,
            surface,
            out uint count
        );
        Span<VkSurfaceFormatKHR> formats = new VkSurfaceFormatKHR[count];
        if (result == VkResult.Success)
            result = _device.InstanceApi.vkGetPhysicalDeviceSurfaceFormatsKHR(_device.PhysicalDevice, surface, formats);

        // Without the list, the window gets the last format below, which most surfaces have.
        if (result != VkResult.Success)
        {
            Log.Warn($"The window's surface did not give its formats: {result}.");
            formats = [];
        }

        foreach (VkSurfaceFormatKHR format in formats)
        {
            bool isSrgb = format.format is VkFormat.B8G8R8A8Srgb or VkFormat.R8G8B8A8Srgb;
            if (isSrgb && format.colorSpace == VkColorSpaceKHR.SrgbNonLinear)
                return format;
        }

        foreach (VkSurfaceFormatKHR format in formats)
        {
            if (format.format.ToGpu() != GpuFormat.Unknown)
                return format;
        }

        return formats.Length > 0
            ? formats[0]
            : new VkSurfaceFormatKHR(VkFormat.B8G8R8A8Unorm, VkColorSpaceKHR.SrgbNonLinear);
    }

    /// <summary>
    /// Picks FIFO while vsync is on, because it waits for the display and every surface has it.
    /// </summary>
    /// <remarks>
    /// Otherwise it picks the first of <see cref="_unsyncedModes"/> that the surface has in <paramref name="modes"/>,
    /// else FIFO.
    /// </remarks>
    private VkPresentModeKHR PickPresentMode(VkPresentModeKHR[] modes)
    {
        if (_isVSyncOn)
            return VkPresentModeKHR.Fifo;

        foreach (VkPresentModeKHR mode in _unsyncedModes)
        {
            if (modes.Contains(mode))
                return mode;
        }

        return VkPresentModeKHR.Fifo;
    }
}
