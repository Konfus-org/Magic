using System.Numerics;
using Magic.Graphics.Views;

namespace Magic.DeferredRendering.Culling;

/// <summary>
/// Other views of the world's opaque instances, which a gem makes for each view and draws into, such as a view from
/// above: the culling keeps the opaque instances that each one sees.
/// </summary>
/// <param name="ClipFromWorld">The matrix of each view.</param>
/// <param name="Frustums">The frustum of each view, which the culling keeps the instances in.</param>
/// <param name="TexelSizes">The metres across a texel of each view, which the levels of detail of its instances
/// follow.</param>
public readonly record struct AuxiliaryViews(
    ReadOnlyMemory<Matrix4x4> ClipFromWorld,
    ReadOnlyMemory<GpuFrustum> Frustums,
    ReadOnlyMemory<float> TexelSizes
);
