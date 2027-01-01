using System.Runtime.InteropServices;

namespace Magic.Graphics.Gpu;

// The twin of BakeOcclusionConstants in Shading/Occlusion.slang.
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
