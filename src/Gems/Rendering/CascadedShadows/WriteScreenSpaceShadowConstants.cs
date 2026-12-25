using System.Numerics;
using System.Runtime.InteropServices;

namespace Magic.CascadedShadows;

/// <summary>
/// The twin of <c>WriteScreenSpaceShadowConstants</c> in <c>CascadedShadows/ScreenSpaceShadows.slang</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct WriteScreenSpaceShadowConstants
{
    public Vector4 LightCoordinate;
    public uint Depth;
    public uint Output;
    public uint Width;
    public uint Height;
}
