using Magic.Graphics.Api;

namespace Magic.ScreenSpaceReflections;

/// <summary>
/// The rays of a view, which the first step marches: the texture of where each pixel's ray hits, and whether a
/// reflection light lit the smooth surfaces, which ends the rays at a smaller roughness.
/// </summary>
public readonly record struct SsrRays(GpuTexture Hits, bool HasReflectionLight);
