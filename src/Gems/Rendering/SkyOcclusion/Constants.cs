using System.Numerics;
using System.Runtime.InteropServices;

namespace Magic.SkyOcclusion;

/// <summary>
/// The twin of <c>BlurHeightsConstants</c> in <c>SkyOcclusion/BlurHeights.slang</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct BlurHeightsConstants
{
    public uint Depth;
    public uint Across;
    public uint Heights;
    public uint Size;
    public float Top;
    public float DepthRange;
    public uint Raw;
}

/// <summary>
/// The twin of <c>ScreenVisibilityConstants</c> in <c>SkyOcclusion/ScreenVisibility.slang</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct ScreenVisibilityConstants
{
    public uint View;
    public uint Depth;
    public uint Occlusion;
    public uint Target;
    public uint Normal;
    public uint Layers;
}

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
