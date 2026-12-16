using System.Numerics;
using System.Runtime.InteropServices;

namespace Magic.DeferredRendering;

/// <summary>
/// The twin of <c>GpuLights</c> in <c>DeferredRendering/Lights.slang</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public record struct GpuLights
{
    public GpuDirectionalLight DirectionalLight;
    public Vector4 AmbientColor;

    /// <summary>
    /// The ambient floor, which the ambient occlusion darkens, in nits for each channel, as the renderer sets it. W is
    /// 1 for a fixed floor, which the floor of an ambiance image does not replace, and 0 for one that it does.
    /// </summary>
    public Vector4 AmbientFloor;
    public uint ClusterDimensionsX;
    public uint ClusterDimensionsY;
    public uint ClusterDimensionsZ;
    public uint ClusterCount;
    public Vector4 ClusterFactors;
    public uint DirectionalLightCount;
    public uint ClusteredLights;
    public uint ClusterOffsetsAndCounts;
    public uint ClusterableObjectIndexLists;

    /// <summary>
    /// The table that the rect lights read, and its sampler: Bevy's <c>area_light_luts</c>. 0 while the renderer has
    /// none, and then the clusters hold no rect light.
    /// </summary>
    public uint AreaLightLuts;
    public uint AreaLightLutsSampler;
}
