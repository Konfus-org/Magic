using System.Numerics;
using System.Runtime.InteropServices;
using Magic.Graphics.Api;

namespace Magic.CascadedShadows;

/// <summary>
/// The twin of <c>WriteScreenSpaceShadowConstants</c> in <c>CascadedShadows/ScreenSpaceShadows.slang</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct WriteScreenSpaceShadowConstants
{
    public Vector4 LightCoordinate;
    public GpuTexture Depth;
    public GpuTexture Output;
    public uint Width;
    public uint Height;
}
