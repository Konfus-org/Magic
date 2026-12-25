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
    /// How the window's images are used: drawn into, copied into by the output, and copied from by a screenshot.
    /// </summary>
    /// <remarks>
    /// A surface must allow only the first, so a GPU whose surface does not allow each is not picked.
    /// </remarks>
    public const VkImageUsageFlags ImageUsage =
        VkImageUsageFlags.ColorAttachment | VkImageUsageFlags.TransferDst | VkImageUsageFlags.TransferSrc;

    // How the window's images blend with what is behind the window, most wanted first: the image is opaque, else the
    // window system decides, else the image's alpha blends it. Each surface has at least one.
    private static readonly VkCompositeAlphaFlagsKHR[] _compositeAlphas =
    [
        VkCompositeAlphaFlagsKHR.Opaque,
        VkCompositeAlphaFlagsKHR.Inherit,
        VkCompositeAlphaFlagsKHR.PreMultiplied,
        VkCompositeAlphaFlagsKHR.PostMultiplied,
    ];

    // How frames reach the window without waiting for the display, most wanted first: immediate, which can tear, else
    // mailbox, which never tears but which some drivers hold to the display's rate, as NVIDIA's does on a laptop panel
    // another GPU drives.
    private static readonly VkPresentModeKHR[] _unsyncedModes = [VkPresentModeKHR.Immediate, VkPresentModeKHR.Mailbox];

    private readonly VulkanDevice _device;

    private readonly VulkanTextures _textures;

    private readonly IWindow _window;

    private readonly Log _log;

    private VkSwapchainKHR _swapchain = VkSwapchainKHR.Null;

    // The window's images, as textures of the heap.
    private GpuTexture[] _targets = [];

    private VkSemaphore[] _rendered = [];

    private int _width;

    private int _height;

    private bool _isVSyncOn;

    private int _acquired = -1;

    // The messages since the window last showed an image, and those between the two images before that. A fault can
    // stay for many frames, and each of them can make the images again, also when the window shows them. So a message is
    // logged again only after an image came with no such message.
    private HashSet<string> _messages = [];

    private HashSet<string> _messagesBefore = [];

    public VulkanSwapchain(VulkanDevice device, VulkanTextures textures, IWindow window, Log log)
    {
        _device = device;
        _textures = textures;
        _window = window;
        _log = log;
        Track(() => Destroy(_device, _textures, _swapchain, _targets, _rendered));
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
            Recreate(isVSyncOn);

        if (_swapchain.IsNull)
            return GpuTexture.None;

        uint index;
        VkResult result = _device.Api.vkAcquireNextImageKHR(_swapchain, ulong.MaxValue, acquired, VkFence.Null, &index);
        if (result == VkResult.ErrorOutOfDateKHR)
        {
            Recreate(isVSyncOn);
            if (_swapchain.IsNull)
                return GpuTexture.None;

            result = _device.Api.vkAcquireNextImageKHR(_swapchain, ulong.MaxValue, acquired, VkFence.Null, &index);
        }

        if (result is not (VkResult.Success or VkResult.SuboptimalKHR))
        {
            string fault = $"The window gave no image to draw into: {result}.";
            if (IsNew(fault))
                _log.Warn(fault);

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
        if (result is VkResult.Success or VkResult.SuboptimalKHR)
        {
            (_messagesBefore, _messages) = (_messages, _messagesBefore);
            _messages.Clear();
        }

        if (result == VkResult.Success)
            return;

        if (result is VkResult.ErrorOutOfDateKHR or VkResult.SuboptimalKHR)
        {
            _width = -1;

            return;
        }

        string fault = $"The window did not take its image: {result}.";
        if (IsNew(fault))
            _log.Warn(fault);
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

    // Frees the images, then the swapchain; nothing when there is none.
    private static void Destroy(
        VulkanDevice device,
        VulkanTextures textures,
        VkSwapchainKHR swapchain,
        GpuTexture[] targets,
        VkSemaphore[] rendered
    )
    {
        if (swapchain.IsNull)
            return;

        FreeImages(device, textures, targets, rendered);
        device.Api.vkDestroySwapchainKHR(swapchain);
    }

    // Waits until the GPU is idle, then frees the textures and semaphores of the images. The swapchain stays.
    private static void FreeImages(
        VulkanDevice device,
        VulkanTextures textures,
        GpuTexture[] targets,
        VkSemaphore[] rendered
    )
    {
        device.WaitIdle();
        foreach (GpuTexture target in targets)
        {
            if (textures.Remove(target.Id) is { } removed)
                textures.Free(target.Id, removed);
        }

        foreach (VkSemaphore semaphore in rendered)
        {
            device.Api.vkDestroySemaphore(semaphore);
        }
    }

    // Makes the swapchain from old, with a texture and a semaphore for each image. The swapchain is null and has no
    // images when the window has no size. A message is logged only when isNew says so.
    private static Result<(VkSwapchainKHR Swapchain, GpuTexture[] Targets, VkSemaphore[] Rendered)> Create(
        VulkanDevice device,
        VulkanTextures textures,
        int windowWidth,
        int windowHeight,
        bool isVSyncOn,
        VkSwapchainKHR old,
        Func<string, bool> isNew,
        Log log
    )
    {
        VkSurfaceKHR surface = device.Surface;
        VkResult result = device.InstanceApi.vkGetPhysicalDeviceSurfaceCapabilitiesKHR(
            device.PhysicalDevice,
            surface,
            out VkSurfaceCapabilitiesKHR capabilities
        );
        if (result != VkResult.Success)
            return Result.Failure($"The window's surface did not give its limits: {result}.");

        uint width =
            capabilities.currentExtent.width == uint.MaxValue
                ? (uint)
                    Math.Clamp(
                        windowWidth,
                        (int)capabilities.minImageExtent.width,
                        (int)capabilities.maxImageExtent.width
                    )
                : capabilities.currentExtent.width;
        uint height =
            capabilities.currentExtent.height == uint.MaxValue
                ? (uint)
                    Math.Clamp(
                        windowHeight,
                        (int)capabilities.minImageExtent.height,
                        (int)capabilities.maxImageExtent.height
                    )
                : capabilities.currentExtent.height;
        if (width == 0 || height == 0)
            return Result.Success((VkSwapchainKHR.Null, Array.Empty<GpuTexture>(), Array.Empty<VkSemaphore>()));

        VkSurfaceFormatKHR format = PickFormat(device, surface, isNew, log);
        result = device.InstanceApi.vkGetPhysicalDeviceSurfacePresentModesKHR(
            device.PhysicalDevice,
            surface,
            out uint modeCount
        );
        VkPresentModeKHR[] modes = new VkPresentModeKHR[modeCount];
        if (result == VkResult.Success)
            result = device.InstanceApi.vkGetPhysicalDeviceSurfacePresentModesKHR(
                device.PhysicalDevice,
                surface,
                modes
            );

        // Without the list, the window has FIFO, which each surface has.
        if (result != VkResult.Success)
        {
            string fault = $"The window's surface did not give its present modes: {result}.";
            if (isNew(fault))
                log.Warn(fault);

            modes = [];
        }

        // Each image is as big as the window, so there are as few as the surface takes: two at least, one drawn while
        // the other is shown, and one more for mailbox to queue a drawn image while one is shown.
        VkPresentModeKHR presentMode = PickPresentMode(modes, isVSyncOn);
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
        if (device.HasFullScreenExclusive)
            createInfo.pNext = &notExclusive;

        result = device.Api.vkCreateSwapchainKHR(&createInfo, out VkSwapchainKHR swapchain);
        if (result != VkResult.Success)
            return Result.Failure($"The window's images could not be made: {result}.");

        result = device.Api.vkGetSwapchainImagesKHR(swapchain, out uint imageCount);
        VkImage[] images = new VkImage[imageCount];
        if (result == VkResult.Success)
            result = device.Api.vkGetSwapchainImagesKHR(swapchain, images);

        if (result != VkResult.Success)
        {
            Destroy(device, textures, swapchain, [], []);

            return Result.Failure($"The window did not give its images: {result}.");
        }

        string summary =
            $"Window images: {imageCount} of {width}x{height}, {presentMode} of {string.Join(", ", modes)}.";
        if (isNew(summary))
            log.Info(summary);

        GpuTexture[] targets = new GpuTexture[imageCount];
        VkSemaphore[] rendered = new VkSemaphore[imageCount];
        TextureDescription description = new(
            new ResourceHandle<GpuTexture>("Window"),
            (int)width,
            (int)height,
            format.format.ToGpu(),
            TextureUsages.ColorTarget | TextureUsages.CopyDestination | TextureUsages.CopySource
        );
        for (int i = 0; i < imageCount; i++)
        {
            Result<GpuTexture> texture = textures.AddWindowTexture(images[i], description);

            if (!texture.Ok)
            {
                Destroy(device, textures, swapchain, targets, rendered);

                return Result.Failure($"The window's image {i} has no place in the heap: {texture.Error}");
            }

            targets[i] = texture.Value;
            result = device.Api.vkCreateSemaphore(out rendered[i]);
            if (result != VkResult.Success)
            {
                Destroy(device, textures, swapchain, targets, rendered);

                return Result.Failure($"The window's image {i} has no semaphore: {result}.");
            }
        }

        return Result.Success((swapchain, targets, rendered));
    }

    // Picks an sRGB 8-bit format that the surface has, else its first format.
    private static VkSurfaceFormatKHR PickFormat(
        VulkanDevice device,
        VkSurfaceKHR surface,
        Func<string, bool> isNew,
        Log log
    )
    {
        VkResult result = device.InstanceApi.vkGetPhysicalDeviceSurfaceFormatsKHR(
            device.PhysicalDevice,
            surface,
            out uint count
        );
        Span<VkSurfaceFormatKHR> formats = new VkSurfaceFormatKHR[count];
        if (result == VkResult.Success)
            result = device.InstanceApi.vkGetPhysicalDeviceSurfaceFormatsKHR(device.PhysicalDevice, surface, formats);

        // Without the list, the window gets the last format below, which most surfaces have.
        if (result != VkResult.Success)
        {
            string fault = $"The window's surface did not give its formats: {result}.";
            if (isNew(fault))
                log.Warn(fault);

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

    // Picks FIFO while vsync is on, because it waits for the display and every surface has it.
    // Otherwise it picks the first of _unsyncedModes that the surface has in modes,
    // else FIFO.
    private static VkPresentModeKHR PickPresentMode(VkPresentModeKHR[] modes, bool isVSyncOn)
    {
        if (isVSyncOn)
            return VkPresentModeKHR.Fifo;

        foreach (VkPresentModeKHR mode in _unsyncedModes)
        {
            if (modes.Contains(mode))
                return mode;
        }

        return VkPresentModeKHR.Fifo;
    }

    // Keeps message, and returns whether the log does not have it yet.
    private bool IsNew(string message) => _messages.Add(message) && !_messagesBefore.Contains(message);

    // Makes the images again, from the swapchain before them, which is destroyed after, whether they are made or not.
    // The window then goes from the old images to the new ones with no gap, and the driver can use the memory of the
    // old images again.
    private void Recreate(bool isVSyncOn)
    {
        VkSwapchainKHR old = _swapchain;
        if (old.IsNotNull)
            FreeImages(_device, _textures, _targets, _rendered);

        // What was freed is named no more, also when Create throws.
        (_swapchain, _targets, _rendered) = (VkSwapchainKHR.Null, [], []);
        (_width, _height, _isVSyncOn) = (_window.Width, _window.Height, isVSyncOn);
        Result<(VkSwapchainKHR Swapchain, GpuTexture[] Targets, VkSemaphore[] Rendered)> made = Create(
            _device,
            _textures,
            _width,
            _height,
            isVSyncOn,
            old,
            IsNew,
            _log
        );
        if (made.Ok)
            (_swapchain, _targets, _rendered) = made.Value;
        else if (IsNew(made.Error))
            _log.Error(made.Error);

        if (old.IsNotNull)
            _device.Api.vkDestroySwapchainKHR(old);
    }
}
