using System.Runtime.InteropServices;
using Magic.Graphics.Graph;

namespace Magic.ScreenSpaceReflections;

/// <summary>
/// The twin of <c>SsrConstants</c> in <c>ScreenSpaceReflections/Ssr.slang</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct SsrConstants
{
    public ScreenSpaceReflectionsSettings Settings;
    public uint View;
    public uint ColorTexture;
    public uint ColorTarget;
    public uint DepthPrepassTexture;
    public uint DepthLinearSampler;
    public uint DepthNearestSampler;
    public uint Normal;
    public uint Albedo;
    public uint Metallic;
    public uint ColorSampler;
    public uint Hits;
    public ImageRef EnvironmentVisibility;
    public uint Layers;

    /// <summary>
    /// 1 while the <c>ScreenSpaceReflections.Raw</c> debug view shows.
    /// </summary>
    public uint IsRaw;
}
