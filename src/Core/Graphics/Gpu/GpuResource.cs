using Magic.Graphics.Api;

namespace Magic.Graphics.Gpu;

// What a GpuResourceCache{TSource, T} gives for an asset: whether it is on the GPU, and its value there.
// Value is default while the asset loads and when it failed.
internal readonly record struct GpuResource<T>(GpuState State, T? Value);
