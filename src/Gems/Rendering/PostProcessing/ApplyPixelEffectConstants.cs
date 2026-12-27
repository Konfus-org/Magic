using System.Runtime.InteropServices;
using Magic.Graphics.Api;

namespace Magic.PostProcessing;

/// <summary>
/// The twin of <c>ApplyPixelEffectConstants</c> in <c>PostProcessing/PixelEffect.slang</c>: the row of one pixel effect
/// pass.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct ApplyPixelEffectConstants
{
    public GpuTexture Source;
    public GpuSampler Sampler;
    public GpuTexture Destination;
    public GpuBuffer Params;
    public uint ParamsOffset;
    public float Weight;
}
