using System.Runtime.InteropServices;
using Magic.Graphics.Api;
using Magic.Graphics.Graph;

namespace Magic.AmbientOcclusion;

/// <summary>
/// The twin of <c>WriteSurfaceOcclusionConstants</c> in <c>AmbientOcclusion/SurfaceOcclusion.slang</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct WriteSurfaceOcclusionConstants
{
    public GpuBuffer View;
    public GpuTexture Depth;
    public GpuTexture Normal;
    public GpuBuffer Layers;
    public GpuTexture Occlusion;
    public GpuTexture DeinterleavedDepth;
    public uint LayerStrideX;
    public uint LayerStrideY;
    public uint OcclusionWidth;
    public uint OcclusionHeight;
    public ImageRef SurfaceOcclusion;
}
