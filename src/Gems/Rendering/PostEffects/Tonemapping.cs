using System.Numerics;
using System.Runtime.InteropServices;

namespace Magic.PostEffects;

/// <summary>
/// The twin of <c>TonemappingConstants</c> in <c>PostEffects/Tonemapping.slang</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct TonemappingConstants
{
    public uint Source;
    public uint Sampler;
    public uint Bloom;
    public uint Exposure;
    public uint Lut;
    public uint Display;
    public float BloomConstant;
    public float BloomDestinationFactor;
    public Vector3 Black;
    public uint Pad;
}
