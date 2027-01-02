namespace Magic.VulkanGraphics.Device;

// What the GPU is and holds: its name, the alignment of an upload's offset, and its device memory.
internal readonly record struct GpuLimits
{
    public required string DeviceName { get; init; }

    // Bytes an upload's offset is a multiple of.
    public required int UploadAlignment { get; init; }

    // Bytes of device memory the GPU has for the heap's resources.
    public required long DeviceMemoryBytes { get; init; }
}
