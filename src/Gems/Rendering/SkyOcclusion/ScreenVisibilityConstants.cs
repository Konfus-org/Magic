using System.Runtime.InteropServices;

namespace Magic.SkyOcclusion;

/// <summary>
/// The twin of <c>ScreenVisibilityConstants</c> in <c>SkyOcclusion/ScreenVisibility.slang</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct ScreenVisibilityConstants
{
    public uint View;
    public uint Depth;
    public uint Occlusion;
    public uint Target;
    public uint Normal;
    public uint Layers;
}
