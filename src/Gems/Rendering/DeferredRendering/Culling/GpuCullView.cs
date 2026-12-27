using System.Numerics;
using System.Runtime.InteropServices;
using Magic.Graphics.Views;

namespace Magic.DeferredRendering.Culling;

/// <summary>
/// The twin of <c>GpuCullView</c> in <c>DeferredRendering/Culling/CullView.slang</c>: a view that a gem writes on the GPU in the
/// frame, which the culling reads (<see cref="CasterViews.GpuViews"/>).
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public record struct GpuCullView
{
    public Matrix4x4 ClipFromWorld;
    public GpuFrustum Planes;
    public float TexelSize;
    public float Extra;
    public float MinRadius;

    /// <summary>
    /// 1 when the view keeps no instance in this frame: the culling skips it, and its list has no draw.
    /// </summary>
    public uint IsSkipped;
}
