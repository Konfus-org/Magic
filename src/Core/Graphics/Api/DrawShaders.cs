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
    /// orthographic shadow view does so that a caster between the light and its near plane still casts.
    /// </summary>
    /// <remarks>
    /// Source: <c>unclipped_depth</c> of <c>UNCLIPPED_DEPTH_ORTHO</c>, Bevy v0.20.1
    /// (https://github.com/bevyengine/bevy).
    /// </remarks>
    public bool HasDepthClamp { get; init; }

    /// <summary>
    /// The shaders of one triangle over the whole target, with the pixel shader <paramref name="name"/> of
    /// <paramref name="module"/>.
    /// </summary>
    /// <remarks>
    /// <see cref="DrawPass.DrawTriangle"/> draws it. Source: the full-screen triangle of
    /// <c>crates/bevy_core_pipeline/src/fullscreen_vertex_shader.wesl</c>, Bevy v0.20.1
    /// (https://github.com/bevyengine/bevy/blob/v0.20.1/crates/bevy_core_pipeline/src/fullscreen_vertex_shader.wesl).
    /// </remarks>
    public static DrawShaders CreateFullscreen(Assets assets, string module, string name) =>
        new(
            ShaderEntry.Create(assets, "Magic/Core/Output", "DrawFullscreenVertex", ShaderStage.Vertex),
            ShaderEntry.Create(assets, module, name, ShaderStage.Pixel)
        )
        {
            Cull = CullMode.None,
        };
}
