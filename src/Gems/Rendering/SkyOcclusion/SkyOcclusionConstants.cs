using System.Numerics;
using System.Runtime.InteropServices;
using Magic.Graphics.Api;

namespace Magic.SkyOcclusion;

/// <summary>
/// The twin of <c>SkyOcclusionConstants</c> in <c>SkyOcclusion/Occlusion.slang</c>: the maps of the gem, which its
/// passes read, and the metres of <see cref="SkyOcclusionSettings"/> that its tests use.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct SkyOcclusionConstants
{
    public GpuTexture Heights;
    public GpuSampler HeightFilter;
    public Vector2 WorldMin;
    public float InverseExtent;
    public GpuTexture SolidHeights;
    public GpuTexture RawSolidHeights;
    public uint Size;
    public GpuTexture HorizonsFirst;
    public GpuTexture HorizonsLast;
    public GpuTexture ScreenVisibility;
    public float NormalOffset;
    public float Falloff;
    public float UnderBias;
    public float HorizonReach;
    public float MinOwnSlopeUp;
}
