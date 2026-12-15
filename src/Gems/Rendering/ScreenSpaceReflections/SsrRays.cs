using Magic.Graphics.Api;

namespace Magic.ScreenSpaceReflections;

/// <summary>
/// The rays of a view, which the first step marches: the texture of where each pixel's ray hits.
/// </summary>
public readonly record struct SsrRays(GpuTexture Hits);
