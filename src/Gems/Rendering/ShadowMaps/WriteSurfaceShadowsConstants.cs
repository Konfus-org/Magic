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
    public GpuBuffer View;
    public GpuTexture Depth;
    public GpuTexture Normal;
    public GpuBuffer Layers;
    public GpuBuffer Shadows;
    public GpuBuffer Lights;
    public GpuBuffer ShadowedLights;
    public uint ShadowedPoints;
    public uint ShadowedCount;
    public ImageRef LocalLightVisibility;
}
