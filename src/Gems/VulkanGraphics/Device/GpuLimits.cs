namespace Magic.VulkanGraphics.Device;

/// <summary>
/// What the GPU is and holds: its name, the alignment of an upload's offset, and its device memory.
/// </summary>
internal readonly record struct GpuLimits
{
    public required string DeviceName { get; init; }

    /// <summary>
    /// Bytes an upload's offset is a multiple of.
    /// </summary>
    public required int UploadAlignment { get; init; }

    /// <summary>
    /// Bytes of device memory the GPU has for the heap's resources.
    /// </summary>
    public required long DeviceMemoryBytes { get; init; }
}
