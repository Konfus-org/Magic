using Magic.Graphics.Graph;
using Magic.Graphics.Shaders;
using Magic.Media;

namespace Magic.Graphics.Api;

/// <summary>
/// A draw pass's shaders and fixed state, which the GPU provider builds into a pipeline for the pass's target formats.
/// </summary>
public readonly record struct DrawShaders(ShaderEntry Vertex, ShaderEntry Pixel)
{
    public DepthMode Depth { get; init; }

    public BlendMode Blend { get; init; }

    public CullMode Cull { get; init; } = CullMode.Back;

    /// <summary>
    /// Clamps the depth of what lies outside the near and the far planes to them, instead of clipping it, as an
    /// orthographic shadow view does so that a caster between the light and its near plane still casts. Bevy's
    /// <c>unclipped_depth</c> of <c>UNCLIPPED_DEPTH_ORTHO</c>.
    /// </summary>
    public bool DepthClamp { get; init; }

    /// <summary>
    /// The shaders of one triangle over the whole target, Bevy's full-screen triangle, with the pixel shader
    /// <paramref name="name"/> of <paramref name="module"/>. <see cref="DrawPass.DrawTriangle"/> draws it.
    /// </summary>
    public static DrawShaders CreateFullscreen(Assets assets, string module, string name) =>
        new(
            ShaderEntry.Create(assets, "Magic/Core/Output", "DrawFullscreenVertex", ShaderStage.Vertex),
            ShaderEntry.Create(assets, module, name, ShaderStage.Pixel)
        )
        {
            Cull = CullMode.None,
        };
}
