using Magic.Graphics.Api;

namespace Magic.DeferredRendering;

/// <summary>
/// The surfaces of a view that the renderer lit, for a pass that draws more surfaces of the view.
/// </summary>
/// <param name="Constants">The view's constants that the shading read. A pass that draws more surfaces uploads them
/// with its own fields set, such as the transmission's.</param>
/// <param name="Shading">The buffer of the constants that the shading read. A pass that reads it reads what the
/// shading reads: the view, the lights, the world, and the environment light.</param>
/// <param name="IsLit">Whether the shaders of the light are built. While they are not, the frame leaves out the pass of
/// the light and clears the lit picture, and no more surfaces are lit over it.</param>
internal readonly record struct LitSurfaces(ShadingConstants Constants, GpuBuffer Shading, bool IsLit);
