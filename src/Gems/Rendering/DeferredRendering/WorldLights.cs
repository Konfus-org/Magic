using Magic.Graphics.Api;

namespace Magic.DeferredRendering;

/// <summary>
/// The point, spot and rect lights of the world on the GPU, which the renderer's light rows feature makes once a frame.
/// </summary>
/// <param name="Rows">
/// A <see cref="GpuLight"/> row for each light: the point lights first, then the spot lights, then the rect lights.
/// </param>
/// <param name="List">
/// The rows of <paramref name="Rows"/>, by the index of the light, for what reads a light on the CPU.
/// </param>
public readonly record struct WorldLights(GpuBuffer Rows, ReadOnlyMemory<GpuLight> List);
