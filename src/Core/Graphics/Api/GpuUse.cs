namespace Magic.Graphics.Api;

/// <summary>
/// A resource a pass touches and how.
/// </summary>
/// <remarks>
/// The GPU provider puts in the barrier from the access before, which can be in the frame before. A read after the
/// same read needs none. A texture's use covers one level, or every level when <see cref="Level"/> is -1.
/// </remarks>
public readonly record struct GpuUse
{
    public GpuUse() { }

    /// <summary>
    /// The buffer's or texture's id, as <see cref="IsTexture"/> says.
    /// </summary>
    public required uint Id { get; init; }

    public required bool IsTexture { get; init; }

    public required GpuAccess Access { get; init; }

    public int Level { get; init; } = -1;
}
