using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Magic.Debugging;
using Magic.Platform;
using Magic.Utils;
using Magic.VulkanGraphics.Heap;
using Magic.VulkanGraphics.Output;
using Vortice.Vulkan;
using static Vortice.Vulkan.Vulkan;

namespace Magic.VulkanGraphics.Device;

/// <summary>
/// Holds the instance, the GPU that was picked, and its device and queue, from the start of the gem to its end.
/// </summary>
/// <remarks>
/// It picks the fastest GPU that has every baseline feature of IGraphicsApi and can show the window. If no GPU fits,
/// the constructor throws, because the gem cannot run without one.
/// </remarks>
internal sealed unsafe class VulkanDevice : Disposable
{
    private const string ValidationLayer = "VK_LAYER_KHRONOS_validation";

    private const string DebugUtilsExtension = "VK_EXT_debug_utils";

    private const string LayerSettingsExtension = "VK_EXT_layer_settings";

    private const string PortabilityEnumerationExtension = "VK_KHR_portability_enumeration";

    private const string PortabilitySubsetExtension = "VK_KHR_portability_subset";

    private const string SwapchainExtension = "VK_KHR_swapchain";

    private const string MemoryBudgetExtension = "VK_EXT_memory_budget";

    private const string DeviceFaultExtension = "VK_EXT_device_fault";

    private const string FullScreenExclusiveExtension = "VK_EXT_full_screen_exclusive";

    private const string SurfaceCapabilities2Extension = "VK_KHR_get_surface_capabilities2";

    // The Vulkan loader's variables for which drivers it loads: the ones it leaves out, by their manifests' names, and
    // the only ones it loads.
    private const string DisabledDriversVariable = "VK_LOADER_DRIVERS_DISABLE";

    private const string SelectedDriversVariable = "VK_LOADER_DRIVERS_SELECT";

    // Dozen's manifests, such as dzn_icd.x64.json.
    private const string DozenDrivers = "*dzn*";

    private readonly Log _log;

    // Whether the driver tells what it knows of a lost device, through VK_EXT_device_fault.
    private readonly bool _hasDeviceFault;

    private bool _hasLoggedLoss;

    // The result of the last wait for the idle GPU: a failure is logged when it differs from the one before.
    private VkResult _lastWaitIdle = VkResult.Success;

    public VulkanDevice(IWindow? window, string gpu, bool wantsValidation, bool wantsSyncValidation, Log log)
    {
        _log = log;
        VkResult started = vkInitialize();
        if (started != VkResult.Success)
            throw new InvalidOperationException($"Vulkan is not installed on this machine: {started}.");

        Track(vkShutdown);

        // Dozen, Vulkan over Direct3D 12, loads Direct3D 12 and each GPU's Direct3D driver, a few hundred MB, for GPUs
        // a native driver gives already: the loader leaves it out, unless the user picks the drivers or no other driver
        // gives a GPU. It reads the variable as it looks for drivers, so a device made again, as after a restart,
        // decides again. The loader has no other way in: it reads only the variables of the process.
        bool isSkippingDozen =
            Environment.GetEnvironmentVariable(DisabledDriversVariable) is null
            && Environment.GetEnvironmentVariable(SelectedDriversVariable) is null;
        if (isSkippingDozen)
        {
            Environment.SetEnvironmentVariable(DisabledDriversVariable, DozenDrivers);
            if (!HasGpu())
            {
                log.Info("Only Dozen gives a GPU, so Vulkan is drawn through Direct3D 12.");
                Environment.SetEnvironmentVariable(DisabledDriversVariable, null);
            }
        }

        // OnMessage gets only what Vulkan passes it, so the messengers carry the log. The handle is freed after the
        // instance is destroyed, which still reports.
        GCHandle<Log> callbackLog = new(log);
        Track(callbackLog.Dispose);

        WindowHandle handle = window?.Handle ?? default;
        bool hasSurfaceCapabilities2;
        try
        {
            HasValidation = wantsValidation && HasLayer(ValidationLayer);
            if (wantsValidation && !HasValidation)
            {
                string message =
                    $"Vulkan does not validate: the loader finds no {ValidationLayer}. Install the Vulkan SDK, "
                    + "or set VK_ADD_LAYER_PATH to the Bin folder of an SDK that the loader does not know.";
                // A setting that the user turned on does nothing.
                log.Warn(message);
            }

            // The validation layer reads its setting for sync validation through its own extension.
            HasSyncValidation = wantsSyncValidation && HasValidation && HasLayerExtension(LayerSettingsExtension);
            if (wantsSyncValidation && HasValidation && !HasSyncValidation)
                log.Warn($"Vulkan does not look for hazards: {ValidationLayer} has no {LayerSettingsExtension}.");

            HashSet<string> instanceExtensions = GetInstanceExtensions();
            HasDebugUtils = instanceExtensions.Contains(DebugUtilsExtension);
            bool hasPortability = instanceExtensions.Contains(PortabilityEnumerationExtension);
            List<string> wantedExtensions = [.. VulkanSurface.GetExtensions(handle.System)];
            if (HasSyncValidation)
                wantedExtensions.Add(LayerSettingsExtension);

            if (HasDebugUtils)
                wantedExtensions.Add(DebugUtilsExtension);

            if (hasPortability)
                wantedExtensions.Add(PortabilityEnumerationExtension);

            // The full-screen-exclusive device extension needs it, and it needs a window's surface extensions.
            hasSurfaceCapabilities2 =
                handle.System != WindowSystem.None && instanceExtensions.Contains(SurfaceCapabilities2Extension);
            if (hasSurfaceCapabilities2)
                wantedExtensions.Add(SurfaceCapabilities2Extension);

            Instance = CreateInstance(
                GetMessengerInfo(callbackLog),
                wantedExtensions,
                HasValidation,
                HasSyncValidation,
                HasDebugUtils,
                hasPortability
            );
        }
        finally
        {
            if (isSkippingDozen)
                Environment.SetEnvironmentVariable(DisabledDriversVariable, null);
        }

        InstanceApi = new VkInstanceApi(Instance);
        Track(() => InstanceApi.vkDestroyInstance());
        if (HasDebugUtils && HasValidation)
        {
            VkDebugUtilsMessengerCreateInfoEXT messengerInfo = GetMessengerInfo(callbackLog);
            VkResult created = InstanceApi.vkCreateDebugUtilsMessengerEXT(
                &messengerInfo,
                out VkDebugUtilsMessengerEXT messenger
            );
            if (created != VkResult.Success)
                log.Warn($"Vulkan's validation messages are not read: {created}.");

            Track(() => InstanceApi.vkDestroyDebugUtilsMessengerEXT(messenger));
        }

        if (handle.System != WindowSystem.None)
        {
            Result<VkSurfaceKHR> surface = VulkanSurface.Create(InstanceApi, handle);
            if (!surface.Ok)
                log.Warn($"The window gives no Vulkan surface, so nothing is drawn into it: {surface.Error}");
            else
            {
                Surface = surface.Value;
                Track(() => InstanceApi.vkDestroySurfaceKHR(Surface));
            }
        }

        Pick picked = PickPhysicalDevice(InstanceApi, Surface, gpu, log);
        PhysicalDevice = picked.Device;
        QueueFamily = picked.QueueFamily;
        Limits = picked.Limits;
        TimestampPeriod = picked.TimestampPeriod;
        TimestampBits = picked.TimestampBits;
        InstanceApi.vkGetPhysicalDeviceMemoryProperties(PhysicalDevice, out VkPhysicalDeviceMemoryProperties memory);
        Memory = memory;
        HasMemoryBudget = picked.Extensions.Contains(MemoryBudgetExtension);

        // A driver can have the extension and not its feature.
        VkPhysicalDeviceFaultFeaturesEXT fault = new();
        if (picked.Extensions.Contains(DeviceFaultExtension))
        {
            VkPhysicalDeviceFeatures2 features = new() { pNext = &fault };
            InstanceApi.vkGetPhysicalDeviceFeatures2(PhysicalDevice, &features);
        }

        _hasDeviceFault = fault.deviceFault;
        HasFullScreenExclusive =
            hasSurfaceCapabilities2 && Surface.IsNotNull && picked.Extensions.Contains(FullScreenExclusiveExtension);

        List<string> deviceExtensions = [];
        if (Surface.IsNotNull)
            deviceExtensions.Add(SwapchainExtension);

        if (picked.Extensions.Contains(PortabilitySubsetExtension))
            deviceExtensions.Add(PortabilitySubsetExtension);

        if (HasMemoryBudget)
            deviceExtensions.Add(MemoryBudgetExtension);

        if (_hasDeviceFault)
            deviceExtensions.Add(DeviceFaultExtension);

        if (HasFullScreenExclusive)
            deviceExtensions.Add(FullScreenExclusiveExtension);

        Device = CreateDevice(InstanceApi, picked, deviceExtensions, _hasDeviceFault);
        Api = new VkDeviceApi(InstanceApi, Device);
        Track(() => Api.vkDestroyDevice());
        // Tracked last, so the GPU is idle before anything is destroyed.
        Track(WaitIdle);
        Api.vkGetDeviceQueue(QueueFamily, 0, out VkQueue queue);
        Queue = queue;
        string api = $"Vulkan {picked.ApiVersion.Major}.{picked.ApiVersion.Minor}.{picked.ApiVersion.Patch}";
        Description =
        [
            new("magic.gems.vulkan_graphics.api", api),
            new("magic.gems.vulkan_graphics.device", Limits.DeviceName),
            new("magic.gems.vulkan_graphics.device.type", picked.KindName),
            new("magic.gems.vulkan_graphics.driver", picked.Driver),
        ];
        string validating = (HasSyncValidation, HasValidation) switch
        {
            (true, _) => ", validating with sync validation",
            (false, true) => ", validating",
            (false, false) => string.Empty,
        };
        log.Info($"GPU: {Limits.DeviceName}, driver {picked.Driver}, {api}{validating}.");
    }

    public VkInstance Instance { get; }

    public VkInstanceApi InstanceApi { get; }

    public VkPhysicalDevice PhysicalDevice { get; }

    public VkDevice Device { get; }

    public VkDeviceApi Api { get; }

    public VkQueue Queue { get; }

    public uint QueueFamily { get; }

    /// <summary>
    /// The window's surface; null headless, or when the window gave none.
    /// </summary>
    public VkSurfaceKHR Surface { get; } = VkSurfaceKHR.Null;

    public GpuLimits Limits { get; }

    public VkPhysicalDeviceMemoryProperties Memory { get; }

    /// <summary>
    /// Nanoseconds per timestamp tick.
    /// </summary>
    public float TimestampPeriod { get; }

    /// <summary>
    /// The valid bits of the queue's timestamps; 0 when the queue writes none.
    /// </summary>
    public uint TimestampBits { get; }

    public bool HasValidation { get; }

    /// <summary>
    /// Whether the validation layer also looks for hazards between commands, such as a missing barrier.
    /// </summary>
    public bool HasSyncValidation { get; }

    /// <summary>
    /// The API and the GPU, as the tags of the gem's meter: the API's version, the device's name and kind, and its
    /// driver.
    /// </summary>
    public IReadOnlyList<KeyValuePair<string, object?>> Description { get; }

    public bool HasDebugUtils { get; }

    /// <summary>
    /// Whether the driver says how much memory the process holds in each heap, and its budget, through
    /// <c>VK_EXT_memory_budget</c>.
    /// </summary>
    public bool HasMemoryBudget { get; }

    /// <summary>
    /// Whether a swapchain can say that it must never own the display, as a window that fills it otherwise can.
    /// </summary>
    public bool HasFullScreenExclusive { get; }

    /// <summary>
    /// Logs one error for the loss of the device, with what the driver knows of it.
    /// </summary>
    /// <remarks>
    /// The device is lost one time, so each call after the first does nothing.
    /// </remarks>
    /// <param name="when">What the device did when the loss showed, to end the sentence "The GPU device was lost".
    /// </param>
    public void ReportLoss(string when)
    {
        if (_hasLoggedLoss)
            return;

        _hasLoggedLoss = true;
        _log.Error($"The GPU device was lost {when}. {DescribeFault()}");
    }

    /// <summary>
    /// Names a Vulkan object for the debugger, when the debug extension is there and the name is not empty.
    /// </summary>
    public void NameObject(VkObjectType type, ulong handle, string name)
    {
        if (!HasDebugUtils || name.Length == 0)
            return;

        VkResult result = InstanceApi.vkSetDebugUtilsObjectNameEXT(Device, type, handle, name);
        if (result != VkResult.Success)
            _log.Verbose($"{name} was not named for the debugger: {result}.");
    }

    /// <summary>
    /// Waits until the GPU has run each frame that it got, so that what a frame uses can be destroyed.
    /// </summary>
    /// <remarks>
    /// A wait that failed is logged, and the caller goes on: a GPU that is lost runs nothing more.
    /// </remarks>
    public void WaitIdle()
    {
        VkResult waited = Api.vkDeviceWaitIdle();
        if (waited != VkResult.Success && waited != _lastWaitIdle)
            _log.Error($"Waiting for the GPU to be idle failed: {waited}.");

        _lastWaitIdle = waited;
    }

    [UnmanagedCallersOnly]
    private static uint OnMessage(
        VkDebugUtilsMessageSeverityFlagsEXT severity,
        VkDebugUtilsMessageTypeFlagsEXT types,
        VkDebugUtilsMessengerCallbackDataEXT* data,
        void* user
    )
    {
        Log log = GCHandle<Log>.FromIntPtr((nint)user).Target;
        // The message ID, such as SYNC-HAZARD-READ-AFTER-WRITE, is not in the text of a sync validation message.
        string message = $"Vulkan {types} [{CString.Read(data->pMessageIdName)}]: {CString.Read(data->pMessage)}";
        if (severity.HasFlag(VkDebugUtilsMessageSeverityFlagsEXT.Error))
            log.Error(message);
        else if (severity.HasFlag(VkDebugUtilsMessageSeverityFlagsEXT.Warning))
            log.Warn(message);
        else
            log.Verbose(message);

        return 0;
    }

    private static bool HasLayer(string name)
    {
        vkEnumerateInstanceLayerProperties(out uint count).ThrowIfFailed("the count of the layers");
        VkLayerProperties[] layers = new VkLayerProperties[count];
        vkEnumerateInstanceLayerProperties(layers).ThrowIfFailed("the list of the layers");

        return layers.Any(layer => CString.Read(layer.layerName) == name);
    }

    // Whether the validation layer gives the instance extension: a layer's extensions are not in the instance's list.
    private static bool HasLayerExtension(string extension)
    {
        fixed (byte* layer = CString.ToBytes(ValidationLayer))
        {
            uint count;
            if (vkEnumerateInstanceExtensionProperties(layer, &count, null) != VkResult.Success)
                return false;

            VkExtensionProperties[] extensions = new VkExtensionProperties[count];
            fixed (VkExtensionProperties* listed = extensions)
            {
                if (vkEnumerateInstanceExtensionProperties(layer, &count, listed) != VkResult.Success)
                    return false;
            }

            return GetNames(extensions).Contains(extension);
        }
    }

    private static HashSet<string> GetInstanceExtensions()
    {
        vkEnumerateInstanceExtensionProperties(out uint count).ThrowIfFailed("the count of the instance's extensions");
        VkExtensionProperties[] extensions = new VkExtensionProperties[count];
        vkEnumerateInstanceExtensionProperties(extensions).ThrowIfFailed("the list of the instance's extensions");

        return GetNames(extensions);
    }

    private static HashSet<string> GetNames(VkExtensionProperties[] extensions) =>
        extensions.Select(extension => CString.Read(extension.extensionName)).ToHashSet(StringComparer.Ordinal);

    private static VkDebugUtilsMessengerCreateInfoEXT GetMessengerInfo(GCHandle<Log> callbackLog) =>
        new()
        {
            messageSeverity = VkDebugUtilsMessageSeverityFlagsEXT.Error | VkDebugUtilsMessageSeverityFlagsEXT.Warning,
            messageType =
                VkDebugUtilsMessageTypeFlagsEXT.Validation
                | VkDebugUtilsMessageTypeFlagsEXT.Performance
                | VkDebugUtilsMessageTypeFlagsEXT.General,
            pfnUserCallback = &OnMessage,
            pUserData = (void*)GCHandle<Log>.ToIntPtr(callbackLog),
        };

    // The first limit of update-after-bind descriptors that is below what the heap's one set holds, with both
    // numbers; null when the GPU holds the heap.
    // Each array of the set reaches every stage, so a stage holds as many descriptors as the set.
    private static string? FindLowHeapLimit(in VkPhysicalDeviceVulkan12Properties limits)
    {
        const uint Resources = VulkanHeap.MaxBuffers + VulkanHeap.MaxSampledImages + VulkanHeap.MaxStorageImages;
        (string Name, uint Has, uint Needs)[] checks =
        [
            ("samplers in a stage", limits.maxPerStageDescriptorUpdateAfterBindSamplers, VulkanHeap.MaxSamplers),
            ("buffers in a stage", limits.maxPerStageDescriptorUpdateAfterBindStorageBuffers, VulkanHeap.MaxBuffers),
            (
                "sampled images in a stage",
                limits.maxPerStageDescriptorUpdateAfterBindSampledImages,
                VulkanHeap.MaxSampledImages
            ),
            (
                "storage images in a stage",
                limits.maxPerStageDescriptorUpdateAfterBindStorageImages,
                VulkanHeap.MaxStorageImages
            ),
            ("resources in a stage", limits.maxPerStageUpdateAfterBindResources, Resources),
            ("samplers in a set", limits.maxDescriptorSetUpdateAfterBindSamplers, VulkanHeap.MaxSamplers),
            ("buffers in a set", limits.maxDescriptorSetUpdateAfterBindStorageBuffers, VulkanHeap.MaxBuffers),
            (
                "sampled images in a set",
                limits.maxDescriptorSetUpdateAfterBindSampledImages,
                VulkanHeap.MaxSampledImages
            ),
            (
                "storage images in a set",
                limits.maxDescriptorSetUpdateAfterBindStorageImages,
                VulkanHeap.MaxStorageImages
            ),
            (
                "descriptors in all pools",
                limits.maxUpdateAfterBindDescriptorsInAllPools,
                Resources + VulkanHeap.MaxSamplers
            ),
        ];
        foreach ((string limit, uint has, uint needs) in checks)
        {
            if (has < needs)
                return $"it has {has} {limit}, and the heap needs {needs}";
        }

        return null;
    }

    // Asks through an instance that it makes for the question and frees.
    private static bool HasGpu()
    {
        VkApplicationInfo application = new() { apiVersion = VkVersion.Version_1_3 };
        VkInstanceCreateInfo createInfo = new() { pApplicationInfo = &application };
        if (vkCreateInstance(&createInfo, out VkInstance probe) != VkResult.Success)
            return false;

        VkInstanceApi api = new(probe);
        VkResult counted = api.vkEnumeratePhysicalDevices(out uint gpus);
        api.vkDestroyInstance();

        return counted == VkResult.Success && gpus > 0;
    }

    private static VkInstance CreateInstance(
        VkDebugUtilsMessengerCreateInfoEXT messenger,
        List<string> extensions,
        bool hasValidation,
        bool hasSyncValidation,
        bool hasDebugUtils,
        bool hasPortability
    )
    {
        using NativeStrings extensionNames = new(extensions);
        using NativeStrings layerNames = new(hasValidation ? [ValidationLayer] : []);
        fixed (byte* applicationName = "Magic\0"u8)
        fixed (byte* syncSettingName = "validate_sync\0"u8)
        {
            VkApplicationInfo application = new()
            {
                pApplicationName = applicationName,
                pEngineName = applicationName,
                apiVersion = VkVersion.Version_1_3,
            };
            // The validation layer reads validate_sync from the chain, through VK_EXT_layer_settings.
            VkBool32 isOn = true;
            VkLayerSettingEXT syncValidation = new()
            {
                pLayerName = hasValidation ? layerNames.Pointers[0] : null,
                pSettingName = syncSettingName,
                type = VkLayerSettingTypeEXT.Bool32,
                valueCount = 1,
                pValues = &isOn,
            };
            VkLayerSettingsCreateInfoEXT settings = new()
            {
                settingCount = 1,
                pSettings = &syncValidation,
                pNext = hasDebugUtils ? &messenger : null,
            };
            // The messenger in the chain catches what the instance's own creation reports.
            void* next = null;
            if (hasSyncValidation)
                next = &settings;
            else if (hasValidation && hasDebugUtils)
                next = &messenger;

            VkInstanceCreateInfo createInfo = new()
            {
                pApplicationInfo = &application,
                flags = hasPortability ? VkInstanceCreateFlags.EnumeratePortabilityKHR : VkInstanceCreateFlags.None,
                enabledExtensionCount = extensionNames.Count,
                ppEnabledExtensionNames = extensionNames.Pointers,
                enabledLayerCount = layerNames.Count,
                ppEnabledLayerNames = layerNames.Pointers,
                pNext = next,
            };
            vkCreateInstance(&createInfo, out VkInstance instance).ThrowIfFailed("an instance");

            return instance;
        }
    }

    // The first GPU whose name contains named. Else a discrete GPU, then an integrated one, then any other, software
    // last.
    private static Pick PickPhysicalDevice(VkInstanceApi api, VkSurfaceKHR surface, string named, Log log)
    {
        api.vkEnumeratePhysicalDevices(out uint count).ThrowIfFailed("the count of the GPUs");
        Span<VkPhysicalDevice> devices = new VkPhysicalDevice[count];
        api.vkEnumeratePhysicalDevices(devices).ThrowIfFailed("the list of the GPUs");
        List<Pick> usable = [];
        List<string> refused = [];
        foreach (VkPhysicalDevice device in devices)
        {
            Result<Pick> examined = Examine(api, surface, device);
            if (examined.Ok)
                usable.Add(examined.Value);
            else
                refused.Add(examined.Error);
        }

        if (usable.Count == 0)
        {
            throw new InvalidOperationException(
                $"No GPU has what Magic needs: Vulkan 1.3 with bindless descriptors and dynamic rendering. "
                    + string.Join(" ", refused)
            );
        }

        if (named.Length == 0)
            return usable.MaxBy(pick => pick.Score);

        int found = usable.FindIndex(pick =>
            pick.Limits.DeviceName.Contains(named, StringComparison.OrdinalIgnoreCase)
        );
        if (found >= 0)
            return usable[found];

        string names = string.Join(", ", usable.Select(pick => pick.Limits.DeviceName));
        log.Warn($"Rendering.Gpu {named} names none of the GPUs that can draw ({names}), so the fastest draws.");

        return usable.MaxBy(pick => pick.Score);
    }

    [SuppressMessage(
        "Style",
        "IDE0045:Convert to conditional expression",
        Justification = "Each refusal reads as one line, which a chain of conditionals would not."
    )]
    private static Result<Pick> Examine(VkInstanceApi api, VkSurfaceKHR surface, VkPhysicalDevice device)
    {
        VkPhysicalDeviceVulkan13Features features13 = new();
        VkPhysicalDeviceVulkan12Features features12 = new() { pNext = &features13 };
        VkPhysicalDeviceVulkan11Features features11 = new() { pNext = &features12 };
        VkPhysicalDeviceFeatures2 features = new() { pNext = &features11 };
        api.vkGetPhysicalDeviceFeatures2(device, &features);
        VkPhysicalDeviceVulkan12Properties properties12 = new();
        VkPhysicalDeviceProperties2 properties = new() { pNext = &properties12 };
        api.vkGetPhysicalDeviceProperties2(device, &properties);
        string name = CString.Read(properties.properties.deviceName);
        api.vkEnumerateDeviceExtensionProperties(device, out uint count)
            .ThrowIfFailed("the count of a GPU's extensions");
        VkExtensionProperties[] listed = new VkExtensionProperties[count];
        api.vkEnumerateDeviceExtensionProperties(device, listed).ThrowIfFailed("the list of a GPU's extensions");
        HashSet<string> extensions = GetNames(listed);

        if (properties.properties.apiVersion < VkVersion.Version_1_3)
            return Result.Failure($"{name} has Vulkan {properties.properties.apiVersion}, below 1.3.");

        VkPhysicalDeviceFeatures core = features.features;
        if (
            !core.samplerAnisotropy
            || !core.multiDrawIndirect
            || !core.drawIndirectFirstInstance
            || !core.fragmentStoresAndAtomics
            || !core.vertexPipelineStoresAndAtomics
            || !core.depthClamp
            || !core.shaderStorageImageReadWithoutFormat
            || !core.shaderStorageImageWriteWithoutFormat
            || !core.textureCompressionBC
        )
        {
            return Result.Failure($"{name} lacks a Vulkan 1.0 feature the renderer needs.");
        }

        if (!features11.shaderDrawParameters)
            return Result.Failure($"{name} lacks shaderDrawParameters.");

        if (
            !features12.descriptorIndexing
            || !features12.runtimeDescriptorArray
            || !features12.shaderSampledImageArrayNonUniformIndexing
            || !features12.shaderStorageBufferArrayNonUniformIndexing
            || !features12.shaderStorageImageArrayNonUniformIndexing
            || !features12.descriptorBindingSampledImageUpdateAfterBind
            || !features12.descriptorBindingStorageImageUpdateAfterBind
            || !features12.descriptorBindingStorageBufferUpdateAfterBind
            || !features12.descriptorBindingPartiallyBound
            || !features12.descriptorBindingUpdateUnusedWhilePending
            || !features12.drawIndirectCount
            || !features12.scalarBlockLayout
        )
        {
            return Result.Failure($"{name} lacks a Vulkan 1.2 feature the renderer needs: the bindless heap.");
        }

        bool has13 =
            features13.dynamicRendering
            && features13.synchronization2
            && features13.maintenance4
            && features13.shaderDemoteToHelperInvocation;
        if (!has13)
            return Result.Failure($"{name} lacks dynamic rendering, synchronization2 or demote to helper invocation.");

        if (FindLowHeapLimit(properties12) is { } lowLimit)
            return Result.Failure($"{name} cannot hold the bindless heap: {lowLimit}.");

        uint queueFamily = FindQueueFamily(api, surface, device, out uint timestampBits);
        if (queueFamily == uint.MaxValue)
            return Result.Failure($"{name} has no queue that draws, computes and shows the window.");

        if (surface.IsNotNull && !extensions.Contains(SwapchainExtension))
            return Result.Failure($"{name} cannot show a window.");

        // How the window's images can be used on the GPU; none when the surface does not say.
        VkImageUsageFlags windowUsage = VulkanSwapchain.ImageUsage;
        if (surface.IsNotNull)
        {
            VkResult asked = api.vkGetPhysicalDeviceSurfaceCapabilitiesKHR(
                device,
                surface,
                out VkSurfaceCapabilitiesKHR capabilities
            );
            windowUsage = asked == VkResult.Success ? capabilities.supportedUsageFlags : VkImageUsageFlags.None;
        }

        if (!windowUsage.HasFlag(VulkanSwapchain.ImageUsage))
        {
            return Result.Failure(
                $"{name} cannot draw into the window's images and copy them to and from: they allow {windowUsage}."
            );
        }

        VkPhysicalDeviceLimits limits = properties.properties.limits;
        (int score, string kindName) = properties.properties.deviceType switch
        {
            VkPhysicalDeviceType.DiscreteGpu => (4, "discrete"),
            VkPhysicalDeviceType.IntegratedGpu => (3, "integrated"),
            VkPhysicalDeviceType.VirtualGpu => (2, "virtual"),
            VkPhysicalDeviceType.Cpu => (0, "software"),
            VkPhysicalDeviceType.Other => (1, "other"),
            _ => (1, "other"),
        };

        api.vkGetPhysicalDeviceMemoryProperties(device, out VkPhysicalDeviceMemoryProperties memory);
        long memoryBytes = 0;
        for (int i = 0; i < memory.memoryHeapCount; i++)
        {
            if (memory.memoryHeaps[i].flags.HasFlag(VkMemoryHeapFlags.DeviceLocal))
                memoryBytes += (long)memory.memoryHeaps[i].size;
        }

        return Result.Success(
            new Pick
            {
                Device = device,
                QueueFamily = queueFamily,
                Score = score,
                ApiVersion = properties.properties.apiVersion,
                KindName = kindName,
                Driver = $"{CString.Read(properties12.driverName)} {CString.Read(properties12.driverInfo)}",
                TimestampPeriod = limits.timestampPeriod,
                TimestampBits = timestampBits,
                Extensions = extensions,
                Limits = new GpuLimits
                {
                    DeviceName = name,
                    UploadAlignment = (int)Math.Max(limits.optimalBufferCopyOffsetAlignment, 16),
                    DeviceMemoryBytes = memoryBytes,
                },
            }
        );
    }

    // uint.MaxValue when no queue family draws, computes and shows the window. The valid bits of the family's
    // timestamps are 0 when it has none.
    private static uint FindQueueFamily(
        VkInstanceApi api,
        VkSurfaceKHR surface,
        VkPhysicalDevice device,
        out uint timestampBits
    )
    {
        timestampBits = 0;
        api.vkGetPhysicalDeviceQueueFamilyProperties(device, out uint count);
        Span<VkQueueFamilyProperties> families = new VkQueueFamilyProperties[count];
        api.vkGetPhysicalDeviceQueueFamilyProperties(device, families);
        for (uint i = 0; i < count; i++)
        {
            VkQueueFlags flags = families[(int)i].queueFlags;
            if (!flags.HasFlag(VkQueueFlags.Graphics) || !flags.HasFlag(VkQueueFlags.Compute))
                continue;

            timestampBits = families[(int)i].timestampValidBits;
            if (surface.IsNull)
                return i;

            // A family that does not answer is one that does not show the window.
            VkResult asked = api.vkGetPhysicalDeviceSurfaceSupportKHR(device, i, surface, out VkBool32 canPresent);
            if (asked == VkResult.Success && canPresent)
                return i;
        }

        return uint.MaxValue;
    }

    private static VkDevice CreateDevice(VkInstanceApi api, in Pick pick, List<string> extensions, bool hasDeviceFault)
    {
        using NativeStrings extensionNames = new(extensions);
        VkPhysicalDeviceFaultFeaturesEXT fault = new() { deviceFault = true };
        VkPhysicalDeviceVulkan13Features features13 = new()
        {
            pNext = hasDeviceFault ? &fault : null,
            dynamicRendering = true,
            synchronization2 = true,
            maintenance4 = true,
            shaderDemoteToHelperInvocation = true,
        };
        VkPhysicalDeviceVulkan12Features features12 = new()
        {
            pNext = &features13,
            descriptorIndexing = true,
            runtimeDescriptorArray = true,
            shaderSampledImageArrayNonUniformIndexing = true,
            shaderStorageBufferArrayNonUniformIndexing = true,
            shaderStorageImageArrayNonUniformIndexing = true,
            descriptorBindingSampledImageUpdateAfterBind = true,
            descriptorBindingStorageImageUpdateAfterBind = true,
            descriptorBindingStorageBufferUpdateAfterBind = true,
            descriptorBindingPartiallyBound = true,
            descriptorBindingUpdateUnusedWhilePending = true,
            drawIndirectCount = true,
            scalarBlockLayout = true,
        };
        VkPhysicalDeviceVulkan11Features features11 = new() { pNext = &features12, shaderDrawParameters = true };
        VkPhysicalDeviceFeatures2 features = new()
        {
            pNext = &features11,
            features = new VkPhysicalDeviceFeatures
            {
                samplerAnisotropy = true,
                multiDrawIndirect = true,
                drawIndirectFirstInstance = true,
                fragmentStoresAndAtomics = true,
                // The heap's buffers are writable in every stage, vertex stages included.
                vertexPipelineStoresAndAtomics = true,
                // The cascades of the sun clamp the depth of the casters in front of their near planes.
                depthClamp = true,
                shaderStorageImageReadWithoutFormat = true,
                shaderStorageImageWriteWithoutFormat = true,
                textureCompressionBC = true,
            },
        };

        float priority = 1;
        VkDeviceQueueCreateInfo queue = new()
        {
            queueFamilyIndex = pick.QueueFamily,
            queueCount = 1,
            pQueuePriorities = &priority,
        };
        VkDeviceCreateInfo createInfo = new()
        {
            pNext = &features,
            queueCreateInfoCount = 1,
            pQueueCreateInfos = &queue,
            enabledExtensionCount = extensionNames.Count,
            ppEnabledExtensionNames = extensionNames.Pointers,
        };
        api.vkCreateDevice(pick.Device, &createInfo, out VkDevice device)
            .ThrowIfFailed($"a device on {pick.Limits.DeviceName}");

        return device;
    }

    // What the driver knows of the loss of the device: its description, the addresses of the fault and the vendor's
    // codes (vkGetDeviceFaultInfoEXT).
    private string DescribeFault()
    {
        if (!_hasDeviceFault)
            return $"The driver has no {DeviceFaultExtension}, so it gives no cause.";

        VkDeviceFaultCountsEXT counts = new();
        VkResult counted = Api.vkGetDeviceFaultInfoEXT(&counts, null);
        if (counted != VkResult.Success)
            return $"The driver gives no cause: {counted}.";

        // The vendor's binary dump is not read: the log holds text.
        counts.vendorBinarySize = 0;
        VkDeviceFaultAddressInfoKHR[] addresses = new VkDeviceFaultAddressInfoKHR[counts.addressInfoCount];
        VkDeviceFaultVendorInfoKHR[] vendors = new VkDeviceFaultVendorInfoKHR[counts.vendorInfoCount];
        fixed (VkDeviceFaultAddressInfoKHR* firstAddress = addresses)
        fixed (VkDeviceFaultVendorInfoKHR* firstVendor = vendors)
        {
            VkDeviceFaultInfoEXT info = new()
            {
                pAddressInfos = addresses.Length > 0 ? firstAddress : null,
                pVendorInfos = vendors.Length > 0 ? firstVendor : null,
            };
            VkResult read = Api.vkGetDeviceFaultInfoEXT(&counts, &info);
            if (read is not (VkResult.Success or VkResult.Incomplete))
                return $"The driver gives no cause: {read}.";

            StringBuilder text = new("The driver says: ");
            text.Append(new string((sbyte*)info.description));
            for (int i = 0; i < (int)counts.addressInfoCount; i++)
            {
                text.Append(
                    CultureInfo.InvariantCulture,
                    $"; address {addresses[i].addressType} at 0x{addresses[i].reportedAddress:X}"
                );
            }

            for (int i = 0; i < (int)counts.vendorInfoCount; i++)
            {
                string description = new((sbyte*)firstVendor[i].description);
                text.Append(
                    CultureInfo.InvariantCulture,
                    $"; vendor fault {description}, code 0x{vendors[i].vendorFaultCode:X}, data 0x{vendors[i].vendorFaultData:X}"
                );
            }

            return text.Append('.').ToString();
        }
    }

    // A GPU that could be used, with what was read of it.
    private readonly record struct Pick
    {
        public required VkPhysicalDevice Device { get; init; }

        public required uint QueueFamily { get; init; }

        public required int Score { get; init; }

        public required VkVersion ApiVersion { get; init; }

        public required string KindName { get; init; }

        // The driver's name and version, as it gives them.
        public required string Driver { get; init; }

        public required float TimestampPeriod { get; init; }

        public required uint TimestampBits { get; init; }

        public required HashSet<string> Extensions { get; init; }

        public required GpuLimits Limits { get; init; }
    }
}
