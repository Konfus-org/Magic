using System.Runtime.InteropServices;

namespace Magic.PostProcessing;

/// <summary>
/// The twin of <c>PixelEffectConstants</c> in <c>PostProcessing/PixelEffect.slang</c>: the row of one pixel effect
/// pass.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct PixelEffectConstants
{
    public uint Source;
    public uint Sampler;
    public uint Destination;
    public uint Params;
    public uint ParamsOffset;
    public float Weight;
}
