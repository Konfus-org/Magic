using System.Numerics;
using System.Runtime.InteropServices;
using Magic.Graphics.Api;

namespace Magic.TemporalAntiAliasing;

/// <summary>
/// The twin of <c>ResolveTaaConstants</c> in <c>TemporalAntiAliasing/Taa.slang</c>: the bindings of Bevy's pass.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct ResolveTaaConstants
{
    public GpuTexture ViewTarget;
    public GpuTexture History;
    public GpuTexture Motion;
    public GpuTexture Depth;
    public GpuSampler NearestSampler;
    public GpuSampler LinearSampler;
    public GpuTexture OutViewTarget;
    public GpuTexture OutHistory;
    public uint Reset;
    public Vector2 Jitter;
    public float Scale;
}
