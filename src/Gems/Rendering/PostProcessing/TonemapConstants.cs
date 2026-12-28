using System.Runtime.InteropServices;
using Magic.Graphics.Api;

namespace Magic.PostProcessing;

/// <summary>
/// The twin of <c>TonemapConstants</c> in <c>PostProcessing/Tonemapping.slang</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct TonemapConstants
{
    public GpuTexture Source;
    public GpuSampler Sampler;
    public GpuTexture Bloom;
    public GpuBuffer Exposure;
    public GpuTexture Lut;
    public GpuTexture Display;
    public float BloomConstant;
}
