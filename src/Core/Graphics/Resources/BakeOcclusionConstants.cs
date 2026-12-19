using System.Runtime.InteropServices;

namespace Magic.Graphics.Resources;

/// <summary>
/// The twin of <c>BakeOcclusionConstants</c> in <c>Shading/Occlusion.slang</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct BakeOcclusionConstants
{
    public uint View;
    public uint World;
    public uint Instance;
    public uint Sides;
    public uint ViewTexels;
    public uint Depth;
}
