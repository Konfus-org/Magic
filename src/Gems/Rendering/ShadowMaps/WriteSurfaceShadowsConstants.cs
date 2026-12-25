using System.Runtime.InteropServices;
using Magic.Graphics.Api;
using Magic.Graphics.Graph;

namespace Magic.ShadowMaps;

/// <summary>
/// The twin of <c>WriteSurfaceShadowsConstants</c> in <c>ShadowMaps/SurfaceShadows.slang</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct WriteSurfaceShadowsConstants
{
    public uint View;
    public uint Depth;
    public uint Normal;
    public uint Layers;
    public uint Shadows;
    public GpuBuffer Lights;
    public GpuBuffer ShadowedLights;
    public uint ShadowedPoints;
    public uint ShadowedCount;
    public ImageRef LocalLightVisibility;
}
