using System.Diagnostics.Metrics;
using Magic.Debugging;
using Magic.Utils;
using Magic.VulkanGraphics.Device;
using Magic.VulkanGraphics.Heap;
using Vortice.Vulkan;

namespace Magic.VulkanGraphics.Frames;

/// <summary>
/// Holds the frames in flight, and takes each one from the start of its commands to the end of its work on the GPU.
/// </summary>
/// <remarks>
/// Two frames take turns, so the CPU records frame n + 1 while the GPU draws frame n. The CPU never waits for more
/// than one frame. Call it only on the render thread.
/// </remarks>
internal sealed unsafe class VulkanFrames : Disposable
{
    public const int InFlight = 2;

    private readonly VulkanDevice _device;

    private readonly VulkanResources _resources;

    private readonly VulkanReadbacks _readbacks;

    private readonly Log _log;

    private readonly VulkanFrame[] _frames = new VulkanFrame[InFlight];

    private int _current;

    private ulong _serial;

    private ulong _completedSerial;

    // The result of the last wait for a frame: a failure is logged when it differs from the one before.
    private VkResult _lastWait = VkResult.Success;

    // The result of the last submit of a frame: a refusal is logged when it differs from the one before.
    private VkResult _lastSubmit = VkResult.Success;

    public VulkanFrames(
        VulkanDevice device,
        VulkanResources resources,
        VulkanReadbacks readbacks,
        Meter meter,
        TimeProvider time,
        Log log
    )
    {
        _device = device;
        _resources = resources;
        _readbacks = readbacks;
        _log = log;
        Histogram<double> passDuration = meter.CreateHistogram<double>(
            "magic.gems.vulkan_graphics.gpu.pass.duration",
            "s",
            "One pass of a frame on the GPU, tagged with its name."
        );
        Histogram<double> frameDuration = meter.CreateHistogram<double>(
            "magic.gems.vulkan_graphics.gpu.frame.duration",
            "s",
            "A frame on the GPU, from its first pass's start to its last's end."
        );
        for (int i = 0; i < InFlight; i++)
        {
            _frames[i] = new VulkanFrame(device, resources.Buffers, i, frameDuration, passDuration, time, log);
        }
    }

    public VulkanFrame Current => _frames[_current];

    /// <summary>
    /// Moves to the next frame and makes it ready to record.
    /// </summary>
    /// <remarks>
    /// It waits for the GPU to finish what that frame last held, frees its trash, finishes its readbacks and reads its
    /// timestamps.
    /// </remarks>
    public void Begin()
    {
        _current = (_current + 1) % InFlight;
        VulkanFrame frame = _frames[_current];
        if (frame.Serial > 0)
        {
            VkResult waited = _device.Api.vkWaitForFences(frame.Fence, true, ulong.MaxValue);
            if (waited != VkResult.Success && waited != _lastWait)
                _log.Error($"Waiting for frame {frame.Serial} failed: {waited}.");

            _lastWait = waited;

            if (waited == VkResult.ErrorDeviceLost)
                _device.ReportLoss($"while it drew frame {frame.Serial}");

            Complete(frame);
        }

        frame.Staging.Begin();
        // A frame that cannot take its commands cannot be given to the GPU, so each of these calls must not fail.
        _device.Api.vkResetFences(frame.Fence).ThrowIfFailed("a frame's fence ready for the frame");
        _device
            .Api.vkResetCommandPool(frame.Pool, VkCommandPoolResetFlags.None)
            .ThrowIfFailed("a frame's command pool empty");
        frame.Serial = ++_serial;
        VkCommandBufferBeginInfo beginInfo = new() { flags = VkCommandBufferUsageFlags.OneTimeSubmit };
        _device
            .Api.vkBeginCommandBuffer(frame.CommandBuffer, &beginInfo)
            .ThrowIfFailed("a frame's command buffer ready for its commands");
    }

    /// <summary>
    /// Ends the commands of the current frame and gives them to the GPU.
    /// </summary>
    /// <remarks>
    /// It gives false when the GPU refused them: then the window's image is not drawn, and <paramref name="rendered"/>
    /// is not signaled. A refused frame still waits for the window's image and signals its fence through a batch with
    /// no commands, so that the next use of the frame does not wait forever. Its readbacks fail. If the GPU refuses
    /// that batch too, the frame holds no submission.
    /// </remarks>
    /// <param name="rendered">
    /// What the GPU signals when the frame has drawn the window's image. Null for a frame that has no window's image:
    /// such a frame also does not wait for one.
    /// </param>
    public bool TrySubmit(VkSemaphore? rendered)
    {
        VulkanFrame frame = Current;
        _device.Api.vkEndCommandBuffer(frame.CommandBuffer).ThrowIfFailed("a frame's commands complete");
        VkCommandBufferSubmitInfo commandInfo = new() { commandBuffer = frame.CommandBuffer };
        VkSemaphoreSubmitInfo wait = new()
        {
            semaphore = frame.Acquired,
            stageMask = VkPipelineStageFlags2.AllCommands,
        };
        VkSemaphoreSubmitInfo signal = new()
        {
            semaphore = rendered ?? VkSemaphore.Null,
            stageMask = VkPipelineStageFlags2.AllCommands,
        };
        bool hasWindow = rendered is not null;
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
        VkResult lastSubmit = _lastSubmit;
        _lastSubmit = result;
        if (result == VkResult.Success)
            return true;

        if (result != lastSubmit)
            _log.Error($"The GPU refused frame {frame.Serial}, so it draws nothing: {result}.");

        if (result == VkResult.ErrorDeviceLost)
            _device.ReportLoss($"before it took frame {frame.Serial}");

        _readbacks.Fail(frame.Serial, $"the GPU refused the frame that reads it: {result}.");
        submit.commandBufferInfoCount = 0;
        submit.signalSemaphoreInfoCount = 0;
        if (_device.Api.vkQueueSubmit2(_device.Queue, 1, &submit, frame.Fence) != VkResult.Success)
            frame.Serial = 0;

        return false;
    }

    /// <summary>
    /// Finishes every frame that the GPU is done with, without waiting.
    /// </summary>
    /// <remarks>
    /// It completes the readbacks and trash that wait while no frame begins, such as during the awaited start of a run.
    /// </remarks>
    public void Poll()
    {
        foreach (VulkanFrame frame in _frames)
        {
            if (frame.Serial == 0)
                continue;

            if (_device.Api.vkGetFenceStatus(frame.Fence) == VkResult.Success)
                Complete(frame);
        }
    }

    // Not tracked: wait idle first, then each frame, then the readbacks.
    protected override void OnDispose()
    {
        _device.WaitIdle();
        foreach (VulkanFrame frame in _frames)
        {
            Complete(frame);
            frame.Dispose();
        }

        _readbacks.Fail(0, "the GPU was shut down first.");
    }

    // Readbacks come before the trash, so a buffer destroyed after its readback was promised is read first.
    private void Complete(VulkanFrame frame)
    {
        _completedSerial = Math.Max(_completedSerial, frame.Serial);
        frame.Serial = 0;
        _readbacks.Complete(_completedSerial);
        foreach (Trash trash in frame.Trash)
        {
            _resources.Free(trash);
        }

        frame.Trash.Clear();
        frame.Timestamps.Complete();
    }
}
