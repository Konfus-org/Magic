using System.Diagnostics.Metrics;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using Magic.CLI;
using Magic.Debugging;
using Magic.Graphics.Api;
using Magic.Graphics.Shaders;
using Magic.Platform;
using Magic.Threading;
using Magic.Utils;
using Magic.VulkanGraphics.Device;
using Magic.VulkanGraphics.Frames;
using Magic.VulkanGraphics.Heap;
using Magic.VulkanGraphics.Memory;
using Magic.VulkanGraphics.Output;
using Magic.VulkanGraphics.Pipelines;

namespace Magic.VulkanGraphics;

/// <summary>
/// Runs the GPU through Vulkan 1.3, with one bindless heap, and submits one frame of commands at a time.
/// </summary>
/// <remarks>
/// Core gives it each frame that the gems recorded. <see cref="Present"/> runs the frame, shows it and begins the
/// next frame. The first frame begins when the object is made. To begin a frame, it waits for the frame two before,
/// gets the window's image, and empties the staging ring for what records next.
/// </remarks>
internal sealed class GraphicsApi : Disposable, IGraphicsApi
{
    // How frames reach the window, read as each frame begins.
    private readonly VulkanGraphicsSettings _settings;

    private readonly Threads _threads;

    private readonly Log _log;

    private readonly VulkanDevice _device;

    private readonly VulkanHeap _heap;

    private readonly VulkanResources _resources;

    private readonly VulkanTransients _transients;

    private readonly VulkanReadbacks _readbacks = new();

    private readonly VulkanFrames _frames;

    private readonly VulkanShaders _shaders;

    private readonly VulkanRecorder _recorder;

    private readonly VulkanSwapchain? _swapchain;

    private readonly VulkanMemoryGauges _memoryGauges;

    private readonly Gauge<int> _barrierCalls;

    private bool _hasLoggedRefusal;

    internal GraphicsApi(
        App app,
        Threads threads,
        IShaderCompiler compiler,
        Metrics metrics,
        IWindow? window,
        VulkanGraphicsSettings settings,
        ValidationSettings validation,
        TimeProvider time,
        Log log
    )
    {
        _settings = settings;
        _threads = threads;
        _log = log;
        // A headless run has the platform's window part too, but the app has no window, so nothing presents to it.
        IWindow? drawn = app.Window is null ? null : window;
        _device = new VulkanDevice(
            drawn,
            settings.Gpu,
            wantsValidation: validation.Enabled || validation.Sync,
            wantsSyncValidation: validation.Sync,
            log
        );

        // The gem's meter goes with it, so nothing holds the gem's code once it unloads. It is tracked before the
        // device, so it is disposed after the device.
        Meter meter = metrics.CreateMeter("Magic.Gems.VulkanGraphics", _device.Description);
        Track(meter);
        Track(_device);
        _memoryGauges = new VulkanMemoryGauges(meter);
        _barrierCalls = meter.CreateGauge<int>(
            "magic.gems.vulkan_graphics.gpu.barrier_calls",
            "{call}",
            "Barrier calls between the batches of the last frame's passes."
        );
        _heap = new VulkanHeap(_device.Api);
        Track(_heap);
        _resources = new VulkanResources(_device, _heap, meter, time);
        Track(_resources);
        _transients = new VulkanTransients(_device, _resources.Textures, _resources.Allocator, _heap, log);
        Track(_transients);
        _frames = new VulkanFrames(_device, _resources, _readbacks, meter, time, log);
        Track(_frames);
        if (drawn is not null && _device.Surface.IsNotNull)
        {
            _swapchain = new VulkanSwapchain(_device, _resources.Textures, drawn, log);
            Track(_swapchain);
        }

        _shaders = new VulkanShaders(
            compiler,
            _resources.Pipelines,
            texture => _resources.Textures[texture.Id]?.Description.Format ?? GpuFormat.Unknown,
            Destroy,
            threads,
            time,
            log
        );
        Track(_shaders);
        _recorder = new VulkanRecorder(_device, _resources, _heap, _shaders, log);

        BeginFrame();
    }

    public GpuTexture WindowTarget { get; private set; }

    public TextureDescription GetDescription(GpuTexture texture) =>
        _resources.Textures[texture.Id]?.Description
        ?? throw new ArgumentException($"Texture {texture.Id} is gone.", nameof(texture));

    public Result<GpuTexture> CreateTexture(in TextureDescription description)
    {
        _threads.ThrowIfNotOn(EngineThread.Render);

        return _resources.Textures.Create(description);
    }

    public Result<GpuBuffer> CreateBuffer(in BufferDescription description)
    {
        _threads.ThrowIfNotOn(EngineThread.Render);

        return _resources.Buffers.Create(description);
    }

    public Result<GpuSampler> CreateSampler(in SamplerDescription description)
    {
        _threads.ThrowIfNotOn(EngineThread.Render);

        return _resources.Samplers.Create(description);
    }

    public void Destroy(GpuTexture texture)
    {
        _threads.ThrowIfNotOn(EngineThread.Render);
        if (_resources.Textures.Remove(texture.Id) is { } removed)
            _frames.Current.Trash.Add(new(texture.Id, removed));
    }

    public void Destroy(GpuBuffer buffer)
    {
        _threads.ThrowIfNotOn(EngineThread.Render);
        if (_resources.Buffers.Remove(buffer.Id) is { } removed)
            _frames.Current.Trash.Add(new(buffer.Id, removed));
    }

    public void Copy(GpuBuffer from, GpuBuffer to, long bytes)
    {
        _threads.ThrowIfNotOn(EngineThread.Render);
        if (_resources.Buffers[from.Id] is { } source && _resources.Buffers[to.Id] is { } destination)
            _recorder.CopyBuffer(_frames.Current.CommandBuffer, source, destination, (ulong)bytes);
    }

    public Result<GpuTexture> TryGetTransientTexture(in TextureDescription description)
    {
        _threads.ThrowIfNotOn(EngineThread.Render);
        VulkanFrame frame = _frames.Current;

        return _transients.TryGet(description, frame.Index, frame.Serial, frame.Trash);
    }

    public void Reload(ulong id)
    {
        _threads.ThrowIfNotOn(EngineThread.Render);
        _shaders.Reload(id);
    }

    public bool IsLeftOut(in GpuPass pass)
    {
        _threads.ThrowIfNotOn(EngineThread.Render);

        return _recorder.GetRecording(pass) == Recording.LeftOut;
    }

    public GpuState GetState(in ShaderEntry entry)
    {
        _threads.ThrowIfNotOn(EngineThread.Render);

        return _shaders.GetState(entry);
    }

    public GpuUpload BeginUpload(int bytes)
    {
        _threads.ThrowIfNotOn(EngineThread.Render);

        VulkanFrame frame = _frames.Current;

        return frame.Staging.Upload(bytes, frame.Trash);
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

        // The frame that records now is the last that can write the buffer.
        return await _readbacks
            .ReadBackAsync(buffer.Id, read, offset, bytes, _frames.Current.Serial)
            .ConfigureAwait(false);
    }

    public void Present(in GpuCommands commands, Span<bool> isLeftOut)
    {
        _threads.ThrowIfNotOn(EngineThread.Render);
        VulkanFrame frame = _frames.Current;

        // A frame that the GPU refuses can lose its number, so the number is taken now.
        ulong serial = frame.Serial;

        // The frames before used the transient block too, so the frame's first use of it waits for all their work.
        Span<Recording> recordings = _recorder.Prepare(
            commands,
            out ReadOnlySpan<(VulkanPipeline? Pipeline, (uint X, uint Y, uint Z) GroupSize)> bound
        );
        if (_transients.Place(commands, frame.Index, recordings))
            _recorder.WaitForAll(frame.CommandBuffer);

        frame.Timestamps.Begin(frame.CommandBuffer, commands.Passes.Length);
        _barrierCalls.Record(_recorder.Record(frame, commands, recordings, bound));

        // A pass that only clears its targets does not write what its draws make.
        for (int i = 0; i < recordings.Length; i++)
        {
            isLeftOut[i] = recordings[i] != Recording.Recorded;
        }

        // The window's image is shown whatever the passes left it as.
        if (_resources.Textures[WindowTarget.Id] is { } window)
            _recorder.TransitionTo(frame.CommandBuffer, window, GpuAccess.Present);

        // A frame with no window's image neither waits for one nor signals that it drew one. A refused frame did not
        // draw the image, so the image is given up and not shown.
        bool isSubmitted = _frames.TrySubmit(WindowTarget.IsNone ? null : _swapchain?.Rendered);
        if (!WindowTarget.IsNone && isSubmitted)
            _swapchain?.Present();
        else if (!WindowTarget.IsNone)
            _swapchain?.GiveUp();

        if (!isSubmitted)
            ReportRefused(serial, commands, recordings);

        _transients.DestroyUnused(serial, frame.Trash);
        _shaders.DestroyUnused();

        // The next frame: what the GPU is done with finished, so a readback awaited completes whether or not anything
        // draws, then its commands begun and the window's next image taken.
        _frames.Poll();
        _memoryGauges.Record(_resources.Allocator, _device.Limits.DeviceMemoryBytes);
        BeginFrame();
    }

    /// <summary>
    /// <c>query vram</c>, which prints the GPU memory: the device and the host memory in the allocator's blocks, their
    /// count, the driver's usage and budget, the device memory of the GPU, and the bytes of each resource by name,
    /// largest first.
    /// </summary>
    internal Command CreateVramQuery() =>
        new(
            "query vram",
            "Prints the device and host memory of the allocator, its blocks, the driver's usage and budget, and each resource",
            _ =>
            {
                VulkanAllocator allocator = _resources.Allocator;
                allocator.FetchBudget();
                GpuMemory memory = allocator.GetMemory();
                JsonObject resources = [];
                // A query, not the frame loop, so LINQ is allowed here.
                foreach (
                    (string name, long resourceBytes) in allocator
                        .GetMemoryByName()
                        .OrderByDescending(pair => pair.Value)
                )
                {
                    resources[name] = resourceBytes;
                }

                // Without the driver's budget, its two values are null.
                return Result.Success<JsonObject?>(
                    new JsonObject
                    {
                        ["deviceBytes"] = memory.DeviceBytes,
                        ["hostBytes"] = memory.HostBytes,
                        ["blocks"] = memory.BlockCount,
                        ["driverUsageBytes"] = memory.DriverUsageBytes,
                        ["driverBudgetBytes"] = memory.DriverBudgetBytes,
                        ["deviceMemoryBytes"] = _device.Limits.DeviceMemoryBytes,
                        ["resources"] = resources,
                    }
                );
            }
        );

    /// <summary>
    /// <c>query gpu</c>, which prints the GPU that draws: the tags of the gem's meter, the device memory and whether
    /// the API validates, also for hazards between commands.
    /// </summary>
    internal Command CreateGpuQuery() =>
        new(
            "query gpu",
            "Prints the GPU that draws: its name, its kind, its driver, the API, its device memory and whether the API validates",
            _ =>
            {
                // A tag is named as an instrument is, and the answer keeps only what comes after the gem's part of the
                // name.
                const string GemPrefix = "magic.gems.vulkan_graphics.";
                JsonObject described = [];
                foreach ((string tag, object? value) in _device.Description)
                {
                    described[tag[GemPrefix.Length..]] = value?.ToString();
                }

                described["deviceMemoryBytes"] = _device.Limits.DeviceMemoryBytes;
                described["isValidating"] = _device.HasValidation;
                described["isSyncValidating"] = _device.HasSyncValidation;

                return Result.Success<JsonObject?>(described);
            }
        );

    // Logs the passes of the first frame that the GPU refused, one time: with the frames before it, which the GPU
    // still drew, they are where to look for the cause.
    private void ReportRefused(ulong serial, in GpuCommands commands, ReadOnlySpan<Recording> recordings)
    {
        if (_hasLoggedRefusal)
            return;

        _hasLoggedRefusal = true;
        StringBuilder passes = new();
        ReadOnlySpan<GpuPass> list = commands.Passes.Span;
        for (int i = 0; i < list.Length; i++)
        {
            passes.Append(i == 0 ? string.Empty : ", ").Append(list[i].Name);
            if (recordings[i] != Recording.Recorded)
                passes.Append(" (").Append(recordings[i]).Append(')');
        }

        _log.Error(
            $"Frame {serial}, the first that the GPU refused, had {list.Length} passes: {passes}. The GPU held the "
                + $"{VulkanFrames.InFlight - 1} frames before it when it refused. It had {_transients.Describe()}."
        );
    }

    // Destroys a pipeline once the frames that use it are done.
    private void Destroy(VulkanPipeline pipeline)
    {
        _resources.Pipelines.Remove(pipeline);
        _frames.Current.Trash.Add(new(0, pipeline));
    }

    private void BeginFrame()
    {
        _frames.Begin();
        WindowTarget = _swapchain?.Acquire(_frames.Current.Acquired, _settings.VSync) ?? GpuTexture.None;
    }
}
