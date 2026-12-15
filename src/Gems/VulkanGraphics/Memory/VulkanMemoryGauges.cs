using System.Diagnostics.Metrics;

namespace Magic.VulkanGraphics.Memory;

/// <summary>
/// Publishes the memory of the GPU on the gem's meter: what the allocator holds, what the driver says, and what the
/// GPU has.
/// </summary>
internal sealed class VulkanMemoryGauges(Meter meter)
{
    // Only the VRAM gauge ends in memory.usage, so the stats window counts no other as the GPU's memory.
    private readonly Gauge<long> _usage = meter.CreateGauge<long>(
        "magic.gems.vulkan_graphics.gpu.memory.usage",
        "By",
        "VRAM in the allocator's blocks, free space included: the blocks in device-local heaps."
    );

    private readonly Gauge<long> _host = meter.CreateGauge<long>(
        "magic.gems.vulkan_graphics.gpu.memory.host",
        "By",
        "System RAM in the allocator's blocks, such as host staging: the blocks in heaps that are not device-local."
    );

    private readonly Gauge<long> _driverUsage = meter.CreateGauge<long>(
        "magic.gems.vulkan_graphics.gpu.memory.driver_usage",
        "By",
        "VRAM the process holds as the driver says, the window's images and the driver's own memory included."
    );

    private readonly Gauge<long> _driverBudget = meter.CreateGauge<long>(
        "magic.gems.vulkan_graphics.gpu.memory.driver_budget",
        "By",
        "VRAM the driver lets the process hold before it moves memory to system RAM."
    );

    private readonly Gauge<int> _blocks = meter.CreateGauge<int>(
        "magic.gems.vulkan_graphics.gpu.memory.blocks",
        "{block}",
        "Blocks of device memory the resources hold: the driver allows a few thousand."
    );

    private readonly Gauge<long> _limit = meter.CreateGauge<long>(
        "magic.gems.vulkan_graphics.gpu.memory.limit",
        "By",
        "Device memory the GPU has for the resources."
    );

    /// <summary>
    /// Records the memory that <paramref name="allocator"/> holds now, and <paramref name="deviceMemoryBytes"/>, the
    /// device memory of the GPU. Call it one time for each frame.
    /// </summary>
    public void Record(VulkanAllocator allocator, long deviceMemoryBytes)
    {
        // The driver is asked only while something listens. Without its budget, the driver's gauges have no value.
        bool isDriverHeard = _driverUsage.Enabled || _driverBudget.Enabled;
        if (isDriverHeard)
            allocator.FetchBudget();

        // The allocator is read only while something listens.
        if (!isDriverHeard && !_usage.Enabled && !_host.Enabled && !_blocks.Enabled && !_limit.Enabled)
            return;

        GpuMemory memory = allocator.GetMemory();
        _usage.Record(memory.DeviceBytes);
        _host.Record(memory.HostBytes);
        _blocks.Record(memory.Blocks);
        _limit.Record(deviceMemoryBytes);
        if (memory.DriverUsageBytes is long driverUsage)
            _driverUsage.Record(driverUsage);

        if (memory.DriverBudgetBytes is long driverBudget)
            _driverBudget.Record(driverBudget);
    }
}
