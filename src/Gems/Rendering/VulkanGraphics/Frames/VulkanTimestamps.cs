using System.Diagnostics.Metrics;
using Magic.Debugging;
using Magic.Utils;
using Magic.VulkanGraphics.Device;
using Vortice.Vulkan;

namespace Magic.VulkanGraphics.Frames;

/// <summary>
/// Measures the GPU time of one frame in flight and of each of its passes, from the timestamps that the frame writes.
/// </summary>
internal sealed unsafe class VulkanTimestamps : Disposable
{
    private const string PassTag = "magic.gems.vulkan_graphics.gpu.pass";

    private readonly VulkanDevice _device;

    private readonly Histogram<double> _frameDuration;

    private readonly Histogram<double> _passDuration;

    private readonly Log _log;

    // The ticks that a timestamp holds: the valid bits of the queue's timestamps.
    private readonly ulong _tickMask;

    // The timestamps written, by query index: a name and which pass it belongs to.
    private readonly List<(string Name, int Pass)> _written = [];

    private VkQueryPool _queries = VkQueryPool.Null;

    // How many timestamps the pool holds.
    private uint _capacity;

    private bool _hasLoggedNoPool;

    // Whether the frame writes timestamps: something listened to the meter when it began, and the pool has room.
    private bool _isTimed;

    public VulkanTimestamps(
        VulkanDevice device,
        Histogram<double> frameDuration,
        Histogram<double> passDuration,
        Log log
    )
    {
        _device = device;
        _frameDuration = frameDuration;
        _passDuration = passDuration;
        _log = log;
        _tickMask = device.TimestampBits >= 64 ? ulong.MaxValue : (1UL << (int)device.TimestampBits) - 1;
        Track(() => _device.Api.vkDestroyQueryPool(_queries));
    }

    /// <summary>
    /// Makes the timestamps ready for a frame of <paramref name="passes"/> passes, whose commands are in
    /// <paramref name="cmd"/>, before its first pass.
    /// </summary>
    /// <remarks>
    /// The frame writes its timestamps only while something listens to the meter, and only when its queue has
    /// timestamps. The pool grows to hold two timestamps for each pass. Call it only after the GPU is done with what
    /// the frame last held.
    /// </remarks>
    public void Begin(VkCommandBuffer cmd, int passes)
    {
        // A frame that the GPU refused was never completed, so its timestamps are still here.
        _written.Clear();
        uint needed = (uint)Math.Max(1, passes * 2);
        _isTimed = _device.TimestampBits > 0 && (_passDuration.Enabled || _frameDuration.Enabled) && TryHold(needed);
        if (_isTimed)
            _device.Api.vkCmdResetQueryPool(cmd, _queries, 0, needed);
    }

    /// <summary>
    /// Writes the next timestamp, named; nothing when the frame is not timed.
    /// </summary>
    public void Write(VkCommandBuffer cmd, string name, int pass)
    {
        if (!_isTimed)
            return;

        uint query = (uint)_written.Count;
        _written.Add((name, pass));
        _device.Api.vkCmdWriteTimestamp2(cmd, VkPipelineStageFlags2.AllCommands, _queries, query);
    }

    /// <summary>
    /// Records the GPU time of the frame, of each pass and of each named stamp, after the GPU is done with the frame.
    /// </summary>
    /// <remarks>
    /// Then it forgets the timestamps. The frame's time is from the first timestamp to the last. A pass's time is from
    /// its first timestamp to its last, and a named stamp's time is from its pass's first, under its name. A frame with
    /// no timestamps records nothing.
    /// </remarks>
    public void Complete()
    {
        // Read back only while something listens to the meter. A frame that was not timed has no timestamps.
        int count = _written.Count;
        ulong* ticks = stackalloc ulong[count];
        bool isRead =
            count > 0
            && (_passDuration.Enabled || _frameDuration.Enabled)
            && _device.Api.vkGetQueryPoolResults(
                _queries,
                0,
                (uint)count,
                (nuint)(count * sizeof(ulong)),
                ticks,
                sizeof(ulong),
                VkQueryResultFlags.Bit64 | VkQueryResultFlags.Wait
            ) == VkResult.Success;
        if (!isRead)
        {
            _written.Clear();

            return;
        }

        // The ticks past the valid bits wrap, so each time is masked to them.
        double secPerTick = _device.TimestampPeriod / 1_000_000_000.0;
        _frameDuration.Record(((ticks[count - 1] - ticks[0]) & _tickMask) * secPerTick);
        int passStart = 0;
        for (int i = 0; i < count; i++)
        {
            (string name, int pass) = _written[i];
            bool isPassStart = i == 0 || _written[i - 1].Pass != pass;
            if (isPassStart)
                passStart = i;

            // A pass's last stamp times the pass; a named stamp in between times itself from the pass's start.
            bool isPassEnd = i == count - 1 || _written[i + 1].Pass != pass;
            if (isPassEnd || !isPassStart)
            {
                _passDuration.Record(
                    ((ticks[i] - ticks[passStart]) & _tickMask) * secPerTick,
                    new KeyValuePair<string, object?>(PassTag, name)
                );
            }
        }

        _written.Clear();
    }

    // Makes the pool hold needed timestamps, at least twice what it held, unless it holds them
    // already. False when the pool cannot be made, which is logged one time.
    private bool TryHold(uint needed)
    {
        if (needed <= _capacity)
            return true;

        uint capacity = Math.Max(needed, _capacity * 2);
        VkQueryPoolCreateInfo queryInfo = new() { queryType = VkQueryType.Timestamp, queryCount = capacity };
        VkResult result = _device.Api.vkCreateQueryPool(&queryInfo, out VkQueryPool grown);
        if (result != VkResult.Success)
        {
            if (!_hasLoggedNoPool)
                _log.Warn($"The frames with {needed / 2} passes have no GPU time: no pool of {capacity} timestamps.");

            _hasLoggedNoPool = true;

            return false;
        }

        // The GPU is done with what the frame last held, so the smaller pool is freed at once.
        _device.Api.vkDestroyQueryPool(_queries);
        _queries = grown;
        _capacity = capacity;

        return true;
    }
}
