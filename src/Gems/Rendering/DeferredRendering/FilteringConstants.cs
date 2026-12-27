using System.Runtime.InteropServices;
using Magic.Graphics.Api;

namespace Magic.DeferredRendering;

/// <summary>
/// The twin of <c>FilteringConstants</c> in <c>DeferredRendering/EnvironmentFilter.slang</c>: Bevy's
/// <c>FilteringConstants</c>, with the heap ids and the sizes of the filter's input and output.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct FilteringConstants
{
    public uint SampleCount;
    public float Roughness;
    public GpuTexture InputTexture;
    public GpuSampler InputSampler;
    public uint InputFaceSize;
    public uint InputLevels;
    public GpuTexture OutputTexture;
    public uint OutputFaceSize;
}
