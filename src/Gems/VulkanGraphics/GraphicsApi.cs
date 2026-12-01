using System.Diagnostics.CodeAnalysis;
using System.Diagnostics.Metrics;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Magic.CommandLine;
using Magic.Debugging;
using Magic.Files;
using Magic.Graphics;
using Magic.Platform;
using Magic.Threading;
using Magic.Utils;
using Magic.Worlds;
using Vortice.Vulkan;

namespace Magic.VulkanGraphics;

/// <summary>
/// Runs the GPU through Vulkan 1.3, with one bindless heap, and submits one frame of commands at a time.
/// </summary>
/// <remarks>
/// Core gives it each frame that the gems recorded. <see cref="Present"/> runs the frame, shows it and begins the
/// next frame. The first frame begins when the object is made. To begin a frame, it waits for the frame two before,
/// gets the window's image, and empties the staging ring for what records next.
/// </remarks>
public sealed class GraphicsApi : Disposable, IGraphicsApi, IHookIntoDomainLoading
{
    /// <summary>
    /// How many frames in a row a named resource may go unasked for before it is destroyed.
    /// </summary>
    private const int UnusedFrames = 3;

    /// <summary>
    /// How frames reach the window, which the render thread reads as each frame begins.
    /// </summary>
    private readonly VulkanGraphicsSettings _settings;

    private readonly Threads _threads;

    private readonly VulkanDevice _device;

    private readonly VulkanHeap _heap;

    private readonly VulkanPipelineCache _pipelineCache;

    private readonly VulkanResources _resources;

    private readonly VulkanFrames _frames;

    private readonly VulkanShaders _shaders;

    private readonly VulkanRecorder _recorder;

    private readonly VulkanSwapchain? _swapchain;

    private readonly Meter _meter;

    private readonly Gauge<long> _memoryUsage;

    private readonly Gauge<long> _memoryHost;

    private readonly Gauge<long> _memoryDriverUsage;

    private readonly Gauge<long> _memoryDriverBudget;

    private readonly Gauge<int> _barrierCalls;

    private readonly VulkanTransients _transients;

    private readonly Gauge<int> _memoryBlocks;

    private readonly Gauge<long> _memoryLimit;

    /// <summary>
    /// The textures, buffers and acceleration structures the graph names, by their name, and the samplers it
    /// asks for, by their description, each with the description it was made to and the frame that last asked for it.
    /// </summary>
    private readonly Dictionary<string, Named<TextureDescription, GpuTexture>> _namedTextures = [];

    private readonly Dictionary<string, Named<BufferDescription, GpuBuffer>> _namedBuffers = [];

    private readonly Dictionary<string, Named<BottomLevelDescription, GpuAcceleration>> _namedBottomLevels = [];

    private readonly Dictionary<string, Named<TopLevelDescription, GpuAcceleration>> _namedTopLevels = [];

    private readonly Dictionary<SamplerDescription, Named<SamplerDescription, GpuSampler>> _samplers = [];

    internal GraphicsApi(
        VulkanGraphicsSettings settings,
        App app,
        Threads threads,
        IShaderCompiler compiler,
        Caches caches,
        IWindow? window = null
    )
    {
        _settings = settings;
        _threads = threads;
        // A headless run has the platform's window part too, but the app has no window, so nothing presents to it.
        IWindow? drawn = app.Window is null ? null : window;
        _device = new VulkanDevice(
            drawn,
            settings.Gpu,
            wantsValidation: IsDebugBuild || settings.IsSyncValidationOn,
            wantsSyncValidation: settings.IsSyncValidationOn
        );

        // The gem's meter goes with it, so nothing holds the gem's code once it unloads.
        _meter = new Meter(new MeterOptions("Magic.Gems.VulkanGraphics") { Tags = _device.Description });
        // Only the VRAM gauge ends in memory.usage, so the stats window counts no other as the GPU's memory.
        _memoryUsage = _meter.CreateGauge<long>(
            "magic.gems.vulkan_graphics.gpu.memory.usage",
            "By",
            "VRAM in the allocator's blocks, free space included: the blocks in device-local heaps."
        );
        _memoryHost = _meter.CreateGauge<long>(
            "magic.gems.vulkan_graphics.gpu.memory.host",
            "By",
            "System RAM in the allocator's blocks, such as host staging: the blocks in heaps that are not device-local."
        );
        _memoryDriverUsage = _meter.CreateGauge<long>(
            "magic.gems.vulkan_graphics.gpu.memory.driver_usage",
            "By",
            "VRAM the process holds as the driver says, the window's images and the driver's own memory included."
        );
        _memoryDriverBudget = _meter.CreateGauge<long>(
            "magic.gems.vulkan_graphics.gpu.memory.driver_budget",
            "By",
            "VRAM the driver lets the process hold before it moves memory to system RAM."
        );
        _memoryBlocks = _meter.CreateGauge<int>(
            "magic.gems.vulkan_graphics.gpu.memory.blocks",
            "{block}",
            "Blocks of device memory the resources hold: the driver allows a few thousand."
        );
        _barrierCalls = _meter.CreateGauge<int>(
            "magic.gems.vulkan_graphics.gpu.barrier_calls",
            "{call}",
            "Barrier calls between the batches of the last frame's passes."
        );
        _memoryLimit = _meter.CreateGauge<long>(
            "magic.gems.vulkan_graphics.gpu.memory.limit",
            "By",
            "Device memory the GPU has for the resources."
        );
        _heap = new VulkanHeap(_device.Api, _device.Features.HasRayQuery);
        _pipelineCache = new VulkanPipelineCache(_device, caches, _meter);
        _resources = new VulkanResources(_device, _heap, _pipelineCache);
        _frames = new VulkanFrames(_device, _resources, _meter);
        _shaders = new VulkanShaders(compiler, _resources, _frames, threads);
        _recorder = new VulkanRecorder(_device, _resources, _heap, _shaders);
        _transients = new VulkanTransients(_device, _resources, _heap);
        if (drawn is not null && _device.Surface.IsNotNull)
            _swapchain = new VulkanSwapchain(_device, _resources, drawn);

        BeginFrame();
    }

    public GpuFeatures Features => _device.Features;

    public GpuTexture WindowTarget { get; private set; }

    /// <summary>
    /// Whether this is a Debug build, which turns the validation layer on when the Vulkan SDK provides it.
    /// </summary>
    private static bool IsDebugBuild =>
#if DEBUG
        true;
#else
        false;
#endif

    /// <summary>
    /// Keeps the pipelines built so far for the next run, in the background, when a world arrived: the first draws of
    /// what a load brought built their pipelines by then.
    /// </summary>
    public Task OnDomainArrivedAsync(CancellationToken cancel)
    {
        Task.Run(() => _pipelineCache.SaveAsync(), CancellationToken.None).FireAndForget();

        return Task.CompletedTask;
    }

    public TextureDescription GetDescription(GpuTexture texture) =>
        _resources.Textures[texture.Id]?.Description
        ?? throw new ArgumentException($"Texture {texture.Id} is gone.", nameof(texture));

    public Result<GpuTexture> GetTexture(in TextureDescription description) =>
        GetNamed(
            _namedTextures,
            description.Name,
            description,
            description.Name,
            static (api, made) => api._resources.CreateTexture(made),
            static (api, texture) => api.Destroy(texture)
        );

    public Result<GpuTexture> GetTransientTexture(in TextureDescription description)
    {
        ThrowIfNotOnRender();
        VulkanFrames.Frame frame = _frames.Current;

        return _transients.Get(description, frame.Index, frame.Serial, frame.Trash);
    }

    public Result<GpuBuffer> GetBuffer(in BufferDescription description)
    {
        ref Named<BufferDescription, GpuBuffer> old = ref CollectionsMarshal.GetValueRefOrNullRef(
            _namedBuffers,
            description.Name
        );
        bool isResized =
            !Unsafe.IsNullRef(ref old)
            && old.Description.Bytes != description.Bytes
            && old.Description with { Bytes = description.Bytes } == description;
        if (isResized)
            return Resize(ref old, description);

        return GetNamed(
            _namedBuffers,
            description.Name,
            description,
            description.Name,
            static (api, made) => api._resources.CreateBuffer(made),
            static (api, buffer) => api.Destroy(buffer)
        );
    }

    public Result<GpuAcceleration> GetAcceleration(in BottomLevelDescription description) =>
        GetNamed(
            _namedBottomLevels,
            description.Name,
            description,
            description.Name,
            static (api, made) => api._resources.CreateAcceleration(made),
            static (api, acceleration) => api.Destroy(acceleration)
        );

    public Result<GpuAcceleration> GetAcceleration(in TopLevelDescription description) =>
        GetNamed(
            _namedTopLevels,
            description.Name,
            description,
            description.Name,
            static (api, made) => api._resources.CreateAcceleration(made),
            static (api, acceleration) => api.Destroy(acceleration)
        );

    public Result<GpuSampler> GetSampler(in SamplerDescription description) =>
        GetNamed(
            _samplers,
            description,
            description,
            "sampler",
            static (api, made) => api._resources.CreateSampler(made),
            static (api, sampler) => api.Destroy(sampler)
        );

    public GpuState GetState(in ShaderEntry shader)
    {
        ThrowIfNotOnRender();

        return _shaders.GetState(shader);
    }

    public GpuUpload BeginUpload(int bytes)
    {
        ThrowIfNotOnRender();

        return _frames.Upload(bytes, _device.Limits.UploadAlignment);
    }

    public async Task<Result<ReadOnlyMemory<byte>>> ReadBackAsync(
        GpuBuffer buffer,
        long offset,
        int bytes,
        CancellationToken cancel
    )
    {
        await _threads.Enter(EngineThread.Render);
        cancel.ThrowIfCancellationRequested();
        if (_resources.Buffers[buffer.Id] is not { } read)
            return Result.Failure($"buffer {buffer.Id} is gone.");

        return await _frames.ReadBackAsync(buffer.Id, read, offset, bytes).ConfigureAwait(false);
    }

    public void Present(in GpuCommands commands)
    {
        ThrowIfNotOnRender();
        VulkanFrames.Frame frame = _frames.Current;

        // The frames before used the transient block too, so the frame's first use of it waits for all their work.
        _recorder.Prepare(commands);
        if (_transients.Place(commands, frame.Index, _recorder))
            _recorder.WaitForAll(frame.CommandBuffer);

        _barrierCalls.Record(_recorder.Record(frame, commands));
        // The window's image is shown whatever the passes left it as.
        if (_resources.Textures[WindowTarget.Id] is { } window)
            _recorder.TransitionTo(frame.CommandBuffer, window, GpuAccess.Present);

        _device.Api.vkEndCommandBuffer(frame.CommandBuffer);
        unsafe
        {
            VkCommandBufferSubmitInfo commandInfo = new() { commandBuffer = frame.CommandBuffer };
            VkSemaphoreSubmitInfo wait = new()
            {
                semaphore = frame.Acquired,
                stageMask = VkPipelineStageFlags2.AllCommands,
            };
            VkSemaphoreSubmitInfo signal = new()
            {
                semaphore = _swapchain?.Rendered ?? VkSemaphore.Null,
                stageMask = VkPipelineStageFlags2.AllCommands,
            };
            bool hasWindow = !WindowTarget.IsNone;
            VkSubmitInfo2 submit = new()
            {
                waitSemaphoreInfoCount = hasWindow ? 1u : 0u,
                pWaitSemaphoreInfos = &wait,
                commandBufferInfoCount = 1,
                pCommandBufferInfos = &commandInfo,
                signalSemaphoreInfoCount = hasWindow ? 1u : 0u,
                pSignalSemaphoreInfos = &signal,
            };
            VkResult result = _device.Api.vkQueueSubmit2(_device.Queue, 1, &submit, frame.Fence);
            if (result != VkResult.Success)
                Log.Error($"The GPU refused the frame: {result}.");
        }

        if (!WindowTarget.IsNone)
            _swapchain?.Present();

        DestroyUnasked();

        // The next frame: what the GPU is done with finished, so a readback awaited completes whether or not anything
        // draws, then its commands begun and the window's next image taken.
        _frames.Poll();
        // The driver is asked only while something listens. Without its budget, the driver's gauges have no value.
        if (_memoryDriverUsage.Enabled || _memoryDriverBudget.Enabled)
            _resources.FetchBudget();

        GpuMemory memory = _resources.GetMemory();
        _memoryUsage.Record(memory.DeviceBytes);
        _memoryHost.Record(memory.HostBytes);
        _memoryBlocks.Record(memory.Blocks);
        _memoryLimit.Record(_device.Limits.DeviceMemoryBytes);
        if (memory.DriverUsageBytes is long driverUsage)
            _memoryDriverUsage.Record(driverUsage);

        if (memory.DriverBudgetBytes is long driverBudget)
            _memoryDriverBudget.Record(driverBudget);

        BeginFrame();
    }

    /// <summary>
    /// The GPU memory, as <c>query vram</c> prints it: the VRAM and the system RAM in the allocator's blocks, their
    /// count, the driver's usage and budget, the device memory, and the bytes of each resource by name, largest first.
    /// </summary>
    [ConsoleQuery(
        "vram",
        "Prints the VRAM and host memory of the allocator, its blocks, the driver's usage and budget, and each resource"
    )]
    internal JsonObject DescribeMemory()
    {
        _resources.FetchBudget();
        GpuMemory memory = _resources.GetMemory();
        JsonObject resources = [];
        // A query, not the frame loop, so LINQ is allowed here.
        foreach (
            (string name, long resourceBytes) in _resources.GetMemoryByName().OrderByDescending(pair => pair.Value)
        )
        {
            resources[name] = resourceBytes;
        }

        // Without the driver's budget, its two values are null.
        return new JsonObject
        {
            ["vramBytes"] = memory.DeviceBytes,
            ["hostBytes"] = memory.HostBytes,
            ["blocks"] = memory.Blocks,
            ["driverUsageBytes"] = memory.DriverUsageBytes,
            ["driverBudgetBytes"] = memory.DriverBudgetBytes,
            ["memoryBytes"] = _device.Limits.DeviceMemoryBytes,
            ["resources"] = resources,
        };
    }

    /// <summary>
    /// The GPU that draws, as <c>query gpu</c> prints it: the tags of the gem's meter, the device memory and whether
    /// the API validates, also for hazards between commands.
    /// </summary>
    [ConsoleQuery(
        "gpu",
        "Prints the GPU that draws: its name, its kind, its driver, the API, its memory and whether the API validates"
    )]
    internal JsonObject Describe()
    {
        // A tag is named as an instrument is, and the answer keeps only what comes after the gem's part of the name.
        const string GemPrefix = "magic.gems.vulkan_graphics.";
        JsonObject described = [];
        foreach ((string tag, object? value) in _device.Description)
        {
            described[tag[GemPrefix.Length..]] = value?.ToString();
        }

        described["memoryBytes"] = _device.Limits.DeviceMemoryBytes;
        described["isValidating"] = _device.HasValidation;
        described["isSyncValidating"] = _device.HasSyncValidation;

        return described;
    }

    // Not tracked: the parts go in an order that reverse creation would break, with a save between them.
    protected override void Dispose(bool disposing)
    {
        if (IsDisposed)
            return;

        _shaders.Dispose();
        _swapchain?.Dispose();
        _frames.Dispose();
        _transients.Dispose();
        _resources.Dispose();
        _heap.Dispose();
        SavePipelineCache();
        _pipelineCache.Dispose();
        _device.Dispose();
        _meter.Dispose();
        base.Dispose(disposing);
    }

    /// <summary>
    /// Keeps the pipelines this run built for the next one.
    /// </summary>
    [SuppressMessage(
        "Usage",
        "VSTHRD002:Avoid problematic synchronous waits",
        Justification = "The gem is disposed after the engine's threads ended, so the wait holds up none."
    )]
    private void SavePipelineCache() => _pipelineCache.SaveAsync().GetAwaiter().GetResult();

    private void Destroy(GpuBuffer buffer)
    {
        if (_resources.Buffers.Remove(buffer.Id) is { } removed)
            _frames.Current.Trash.Add(new(buffer.Id, removed));
    }

    private void Destroy(GpuTexture texture)
    {
        if (_resources.Textures.Remove(texture.Id) is { } removed)
            _frames.Current.Trash.Add(new(texture.Id, removed));
    }

    private void Destroy(GpuSampler sampler)
    {
        if (_resources.Samplers.Remove(sampler.Id) is { } removed)
            _frames.Current.Trash.Add(new(sampler.Id, removed));
    }

    private void Destroy(GpuAcceleration acceleration)
    {
        if (_resources.Accelerations.Remove(acceleration.Id) is { } removed)
            _frames.Current.Trash.Add(new(acceleration.Id, removed));
    }

    private void BeginFrame()
    {
        _frames.Begin();
        _transients.BeginFrame();
        Compact();
        WindowTarget = _swapchain?.Acquire(_frames.Current.Acquired, _settings.IsVSyncOn) ?? GpuTexture.None;
    }

    /// <summary>
    /// Copies each bottom-level structure that a finished frame built into a compacted one, at the start of this
    /// frame's commands.
    /// </summary>
    /// <remarks>
    /// The name takes the copy. The built structure and its scratch are destroyed after this frame runs. The gem that
    /// asks for the structure gets the copy's address this frame, and builds the instances over it again before
    /// anything traces the copy.
    /// </remarks>
    private void Compact()
    {
        foreach ((VulkanAcceleration built, ulong bytes) in _frames.Compactable)
        {
            // Destroyed, or made again, since it was built.
            ref Named<BottomLevelDescription, GpuAcceleration> named = ref CollectionsMarshal.GetValueRefOrNullRef(
                _namedBottomLevels,
                built.Name
            );
            if (Unsafe.IsNullRef(ref named) || !ReferenceEquals(_resources.Accelerations[named.Made.Id], built))
                continue;

            Result<GpuAcceleration> compacted = _resources.Compact(_frames.Current.CommandBuffer, built, bytes);
            if (!compacted.Ok)
            {
                Log.Warn($"{built.Name} keeps its build's size: {compacted.Error}");
                continue;
            }

            Destroy(named.Made);
            named.Made = compacted.Value;
        }

        _frames.Compactable.Clear();
    }

    /// <summary>
    /// Moves the named buffer into a new buffer of the description's size, and copies as much of its contents as fits.
    /// </summary>
    /// <remarks>
    /// The copy runs at the start of this frame's commands, before any pass. The name takes the new buffer. The old
    /// buffer is destroyed after this frame runs.
    /// </remarks>
    private Result<GpuBuffer> Resize(ref Named<BufferDescription, GpuBuffer> named, in BufferDescription description)
    {
        ThrowIfNotOnRender();
        Result<GpuBuffer> created = _resources.CreateBuffer(description);
        if (!created.Ok)
            return Result.Failure($"the {description.Name} was not made: {created.Error}");

        if (_resources.Buffers[named.Made.Id] is { } from && _resources.Buffers[created.Value.Id] is { } to)
        {
            ulong bytes = (ulong)Math.Min(named.Description.Bytes, description.Bytes);
            _recorder.CopyBuffer(_frames.Current.CommandBuffer, from, to, bytes);
        }

        Destroy(named.Made);
        named = new Named<BufferDescription, GpuBuffer>(description, created.Value, _frames.Current.Serial);

        return created;
    }

    /// <summary>
    /// Gets the resource that <paramref name="description"/> makes under <paramref name="key"/> in
    /// <paramref name="named"/>, and marks it as asked for in this frame.
    /// </summary>
    /// <remarks>
    /// It makes the resource on the first ask, and gives the same one while the description stays the same. When the
    /// description changes, it destroys the old resource and makes a new one.
    /// </remarks>
    private Result<T> GetNamed<TKey, TDescription, T>(
        Dictionary<TKey, Named<TDescription, T>> named,
        TKey key,
        TDescription description,
        string name,
        Func<GraphicsApi, TDescription, Result<T>> create,
        Action<GraphicsApi, T> destroy
    )
        where TKey : notnull
        where TDescription : struct, IEquatable<TDescription>
    {
        ThrowIfNotOnRender();
        ulong frame = _frames.Current.Serial;
        ref Named<TDescription, T> old = ref CollectionsMarshal.GetValueRefOrNullRef(named, key);
        if (!Unsafe.IsNullRef(ref old))
        {
            if (old.Description.Equals(description))
            {
                old.Asked = frame;

                return Result.Success(old.Made);
            }

            destroy(this, old.Made);
            named.Remove(key);
        }

        Result<T> created = create(this, description);
        if (!created.Ok)
            return Result.Failure($"the {name} was not made: {created.Error}");

        named[key] = new Named<TDescription, T>(description, created.Value, frame);

        return created;
    }

    /// <summary>
    /// Destroys every named resource no frame asked for in the last <see cref="UnusedFrames"/>, as this frame ends.
    /// </summary>
    private void DestroyUnasked()
    {
        DestroyUnasked(_namedTextures, static (api, texture) => api.Destroy(texture));
        DestroyUnasked(_namedBuffers, static (api, buffer) => api.Destroy(buffer));
        DestroyUnasked(_namedBottomLevels, static (api, acceleration) => api.Destroy(acceleration));
        DestroyUnasked(_namedTopLevels, static (api, acceleration) => api.Destroy(acceleration));
        DestroyUnasked(_samplers, static (api, sampler) => api.Destroy(sampler));
        _transients.DestroyUnasked(_frames.Current.Serial, UnusedFrames, _frames.Current.Trash);
        _shaders.DestroyUnasked();
    }

    private void DestroyUnasked<TKey, TDescription, T>(
        Dictionary<TKey, Named<TDescription, T>> named,
        Action<GraphicsApi, T> destroy
    )
        where TKey : notnull
    {
        ulong frame = _frames.Current.Serial;
        foreach ((TKey key, Named<TDescription, T> entry) in named)
        {
            if (frame - entry.Asked < UnusedFrames)
                continue;

            destroy(this, entry.Made);
            named.Remove(key);
        }
    }

    private void ThrowIfNotOnRender()
    {
        if (!_threads.IsCurrent(EngineThread.Render))
            throw new InvalidOperationException("The GPU's resources and frames are the render thread's.");
    }

    /// <summary>
    /// A named resource, the description it was made to, and the frame that last asked for it.
    /// </summary>
    private record struct Named<TDescription, T>(TDescription Description, T Made, ulong Asked);
}
