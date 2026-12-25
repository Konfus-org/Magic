using System.Runtime.InteropServices;

namespace Magic.SkyOcclusion;

/// <summary>
/// The twin of <c>BlurHeightsConstants</c> in <c>SkyOcclusion/BlurHeights.slang</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct BlurHeightsConstants
{
    public uint Depth;
    public uint Across;
    public uint Heights;
    public uint Size;
    public float Top;
    public float DepthRange;
    public uint Raw;
}
