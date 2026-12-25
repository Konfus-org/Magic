namespace Magic.Graphics.Api;

/// <summary>
/// A buffer by its place in the bindless heap.
/// </summary>
/// <remarks>
/// A shader reads it through the same id, so nothing is bound. <see cref="None"/> is no buffer.
/// </remarks>
public readonly record struct GpuBuffer(uint Id)
{
    public static GpuBuffer None => default;

    public bool IsNone => Id == 0;
}
