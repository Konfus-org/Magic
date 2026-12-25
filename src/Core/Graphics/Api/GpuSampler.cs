namespace Magic.Graphics.Api;

/// <summary>
/// A sampler by its place in the bindless heap.
/// </summary>
/// <remarks>
/// <see cref="None"/> is no sampler.
/// </remarks>
public readonly record struct GpuSampler(uint Id)
{
    public static GpuSampler None => default;

    public bool IsNone => Id == 0;
}
