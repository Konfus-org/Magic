using System.Runtime.InteropServices;
using Magic.Graphics.Api;

namespace Magic.DeferredRendering;

/// <summary>
/// The twin of <c>EnvironmentLightConstants</c> in <c>DeferredRendering/EnvironmentLight.slang</c>: the environment's
/// light that the shading reads (<see cref="EnvironmentLight.Constants"/>).
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct EnvironmentLightConstants
{
    public GpuTexture DiffuseEnvironmentMap;
    public GpuSampler EnvironmentMapSampler;
    public uint DiffuseFaceSize;
    public uint SpecularFaceSize;
    public uint SmallestSpecularMipLevelForView;
    public float IntensityForView;
    public SpecularLevels SpecularEnvironmentMaps;
}
