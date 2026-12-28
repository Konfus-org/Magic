using System.Runtime.InteropServices;
using Magic.Graphics.Api;

namespace Magic.SkyOcclusion;

/// <summary>
/// The twin of <c>BlurHeightsConstants</c> in <c>SkyOcclusion/BlurHeights.slang</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct BlurHeightsConstants
{
    public GpuTexture Depth;
    public GpuTexture Across;
    public GpuTexture Heights;
    public uint Size;
    public float Top;
    public float DepthRange;
    public GpuTexture Raw;
}
