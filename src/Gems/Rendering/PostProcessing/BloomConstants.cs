using System.Numerics;
using System.Runtime.InteropServices;
using Magic.Graphics.Api;

namespace Magic.PostProcessing;

/// <summary>
/// The twin of <c>BloomConstants</c> in <c>PostProcessing/Bloom.slang</c>: Bevy's <c>BloomUniforms</c> for a bloom over
/// the whole picture, and the textures.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct BloomConstants
{
    public GpuTexture Source;
    public GpuTexture Bloom;
    public GpuSampler Sampler;
    public Vector4 ThresholdPrecomputations;

    /// <summary>
    /// The auto exposure's buffer: one float, the view's exposure in stops.
    /// </summary>
    public GpuBuffer Exposure;
}
