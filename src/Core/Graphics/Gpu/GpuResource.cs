using Magic.Graphics.Api;

namespace Magic.Graphics.Gpu;

/// <summary>
/// What a <see cref="GpuResourceCache{TSource, T}"/> gives for an asset: whether it is on the GPU, and its value there.
/// </summary>
/// <remarks>
/// <see cref="Value"/> is default while the asset loads and when it failed.
/// </remarks>
internal readonly record struct GpuResource<T>(GpuState State, T Value)
    where T : struct;
