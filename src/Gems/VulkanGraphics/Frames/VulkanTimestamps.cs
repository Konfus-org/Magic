using System.Diagnostics.Metrics;
using Magic.Utils;
using Magic.VulkanGraphics.Device;
using Vortice.Vulkan;

namespace Magic.VulkanGraphics.Frames;

/// <summary>
/// Measures the GPU time of one frame in flight and of each of its passes, from the timestamps that the frame writes.
/// </summary>
internal sealed unsafe class VulkanTimestamps : Disposable
{
    private const int Capacity = 512;

    private const string PassTag = "magic.gems.vulkan_graphics.gpu.pass";

    private readonly VulkanDevice _device;

    private readonly Histogram<double> _frameDuration;

    private readonly Histogram<double> _passDuration;

    private readonly VkQueryPool _queries;

    // The timestamps written, by query index: a name and which pass it belongs to.
    private readonly List<(string Name, int Pass)> _written = [];

    // Whether the frame writes timestamps: something listened to the meter when it began.
    private bool _isTimed;

    public VulkanTimestamps(VulkanDevice device, Histogram<double> frameDuration, Histogram<double> passDuration)
    {
        _device = device;
        _frameDuration = frameDuration;
        _passDuration = passDuration;
        VkQueryPoolCreateInfo queryInfo = new() { queryType = VkQueryType.Timestamp, queryCount = Capacity };
        device.Api.vkCreateQueryPool(&queryInfo, out _queries).ThrowIfFailed("a frame's query pool");
        Track(() => _device.Api.vkDestroyQueryPool(_queries));
    }

    /// <summary>
    /// Makes the timestamps ready for the frame whose commands begin in <paramref name="cmd"/>.
    /// </summary>
    /// <remarks>
    /// The frame writes its timestamps only while something listens to the meter.
    /// </remarks>
    public void Begin(VkCommandBuffer cmd)
    {
        _isTimed = _passDuration.Enabled || _frameDuration.Enabled;
        if (_isTimed)
            _device.Api.vkCmdResetQueryPool(cmd, _queries, 0, Capacity);
    }

    /// <summary>
    /// Writes the next timestamp, named; nothing when the frame is not timed or has no room for more.
    /// </summary>
    public void Write(VkCommandBuffer cmd, string name, int pass)
    {
        if (!_isTimed || _written.Count >= Capacity)
            return;

        uint query = (uint)_written.Count;
        _written.Add((name, pass));
        _device.Api.vkCmdWriteTimestamp2(cmd, VkPipelineStageFlags2.AllCommands, _queries, query);
    }

    /// <summary>
    /// Records the GPU time of the frame, of each pass and of each named stamp, after the GPU is done with the frame.
    /// Then it forgets the timestamps.
    /// </summary>
    /// <remarks>
    /// The frame's time is from the first timestamp to the last. A pass's time is from its first timestamp to its
    /// last, and a named stamp's time is from its pass's first, under its name. A frame with no timestamps records
    /// nothing.
    /// </remarks>
    public void Complete()
    {
        // Read back only while something listens to the meter. A frame that was not timed has no timestamps.
        int count = _written.Count;
        if (count == 0 || !(_passDuration.Enabled || _frameDuration.Enabled))
        {
            _written.Clear();

            return;
        }

        ulong* ticks = stackalloc ulong[count];
        VkResult read = _device.Api.vkGetQueryPoolResults(
            _queries,
            0,
            (uint)count,
            (nuint)(count * sizeof(ulong)),
            ticks,
            sizeof(ulong),
            VkQueryResultFlags.Bit64 | VkQueryResultFlags.Wait
        );
        if (read != VkResult.Success)
        {
            _written.Clear();

            return;
        }

        double secPerTick = _device.TimestampPeriod / 1_000_000_000.0;
        _frameDuration.Record((ticks[count - 1] - ticks[0]) * secPerTick);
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
                    (ticks[i] - ticks[passStart]) * secPerTick,
                    new KeyValuePair<string, object?>(PassTag, name)
                );
            }
        }

        _written.Clear();
    }
}
