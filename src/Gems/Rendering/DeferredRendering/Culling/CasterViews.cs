using System.Numerics;
using Magic.Graphics.Api;
using Magic.Graphics.Views;

namespace Magic.DeferredRendering.Culling;

/// <summary>
/// Views from the lights, which a gem makes for each view, such as for shadow maps: the culling keeps the casters
/// that each one sees.
/// </summary>
/// <param name="ClipFromWorld">The matrix of each view.</param>
/// <param name="Frustums">The frustum of each view, which the culling keeps the casters in: Bevy's frustum of each
/// light view, which a point or spot light ends at its range.</param>
/// <param name="TexelSizes">The metres across a texel of each view's map, which the levels of detail of its casters
/// follow; 0 for a view whose casters follow the camera's levels, and for a GPU view, whose own row holds it.</param>
/// <param name="GpuViews">The views that the gem writes on the GPU in <see cref="CullStage.LightViewSetup"/>, a
/// <see cref="GpuCullView"/> each, whose frustums, texel sizes and least radii replace those of the first views. None
/// when it writes none.</param>
/// <param name="GpuViewCount">How many of the first views the GPU views replace.</param>
/// <param name="MaskedViewCount">How many of the first views keep only the casters whose shadow can fall on what the
/// camera sees, at most <paramref name="GpuViewCount"/>. The views after them keep each caster in their frustum, as a
/// map that outlasts the frame needs.</param>
/// <param name="Modes">How the casters of each view pick their level of detail; empty when each view has
/// <see cref="CullViewMode.Pick"/>.</param>
public readonly record struct CasterViews(
    ReadOnlyMemory<Matrix4x4> ClipFromWorld,
    ReadOnlyMemory<GpuFrustum> Frustums,
    ReadOnlyMemory<float> TexelSizes,
    GpuBuffer GpuViews = default,
    int GpuViewCount = 0,
    int MaskedViewCount = 0,
    ReadOnlyMemory<CullViewMode> Modes = default
) { }

/// <summary>
/// How the casters of a light view pick what they draw (the view's row in the culling).
/// </summary>
public enum CullViewMode : uint
{
    /// <summary>
    /// The levels follow the view's texel size: the camera's levels for a texel size of 0.
    /// </summary>
    Pick = 0,

    /// <summary>
    /// Each caster draws its finest level as a mesh, never as a proxy: a view of a point or a spot light, whose map is
    /// kept across frames and whose texels are not a place on the screen.
    /// </summary>
    Finest = 1,
}
