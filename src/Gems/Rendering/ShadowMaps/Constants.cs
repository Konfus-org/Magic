using System.Runtime.InteropServices;
using Magic.Graphics.Api;
using Magic.Graphics.Graph;

namespace Magic.ShadowMaps;

/// <summary>
/// The twin of <c>ShadowConstants</c> in <c>ShadowMaps/Shadows.slang</c>: what the pass of the surfaces' shadows reads
/// of the shadow maps.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct ShadowConstants
{
    public GpuSampler Sampler;

    /// <summary>
    /// A <see cref="GpuShadowLight"/> row for each clustered light, by its index.
    /// </summary>
    public GpuBuffer Lights;
}

/// <summary>
/// The twin of <c>SurfaceShadowsConstants</c> in <c>ShadowMaps/SurfaceShadows.slang</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct SurfaceShadowsConstants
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
