using System.Numerics;
using System.Runtime.InteropServices;

namespace Magic.SkyOcclusion;

/// <summary>
/// The twin of <c>SkyOcclusionConstants</c> in <c>SkyOcclusion/Occlusion.slang</c>: the maps of the gem, which its
/// passes read, and the metres of <see cref="SkyOcclusionSettings"/> that its tests use.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct SkyOcclusionConstants
{
    public uint Heights;
    public uint HeightFilter;
    public Vector2 WorldMin;
    public float InverseExtent;
    public uint SolidHeights;
    public uint RawSolidHeights;
    public uint Size;
    public uint HorizonsFirst;
    public uint HorizonsLast;
    public uint ScreenVisibility;
    public float NormalOffset;
    public float Falloff;
    public float UnderBias;
    public float HorizonReach;
    public float OwnSlopeLeastUp;
}
