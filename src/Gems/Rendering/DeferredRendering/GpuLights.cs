using System.Numerics;
using System.Runtime.InteropServices;
using Magic.Graphics.Api;

namespace Magic.DeferredRendering;

/// <summary>
/// The twin of <c>GpuLights</c> in <c>DeferredRendering/Lights.slang</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct GpuLights
{
    public GpuDirectionalLight DirectionalLight;

    /// <summary>
    /// The world's ambiance (<see cref="Graphics.Worlds.WorldFrame.Ambiance"/>), which holds where no ambiance of a
    /// volume does.
    /// </summary>
    public GpuAmbiance Ambiance;

    /// <summary>
    /// The light that the brightest directional light gives the ground, in lux, which the floor of an ambiance follows
    /// (<see cref="Graphics.Worlds.GpuWorld.Illuminance"/>).
    /// </summary>
    public float Illuminance;
    public uint ClusterDimensionsX;
    public uint ClusterDimensionsY;
    public uint ClusterDimensionsZ;
    public uint ClusterCount;
    public Vector4 ClusterFactors;
    public uint DirectionalLightCount;
    public GpuBuffer ClusteredLights;
    public GpuBuffer ClusterOffsetsAndCounts;
    public GpuBuffer ClusterableObjectIndexLists;

    /// <summary>
    /// The table that the rect lights read, and its sampler: Bevy's <c>area_light_luts</c>. 0 while the renderer has
    /// none, and then the clusters hold no rect light.
    /// </summary>
    public GpuTexture AreaLightLuts;
    public GpuSampler AreaLightLutsSampler;
}
