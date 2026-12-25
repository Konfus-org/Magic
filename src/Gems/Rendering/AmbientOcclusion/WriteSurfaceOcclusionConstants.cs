using System.Runtime.InteropServices;
using Magic.Graphics.Graph;

namespace Magic.AmbientOcclusion;

/// <summary>
/// The twin of <c>WriteSurfaceOcclusionConstants</c> in <c>AmbientOcclusion/Surfaces.slang</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct WriteSurfaceOcclusionConstants
{
    public uint View;
    public uint Depth;
    public uint Normal;
    public uint Layers;
    public uint Occlusion;
    public uint DeinterleavedDepth;
    public uint LayerStrideX;
    public uint LayerStrideY;
    public uint OcclusionWidth;
    public uint OcclusionHeight;
    public ImageRef SurfaceOcclusion;
}
