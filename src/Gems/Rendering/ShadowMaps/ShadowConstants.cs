using System.Runtime.InteropServices;
using Magic.Graphics.Api;

namespace Magic.ShadowMaps;

/// <summary>
/// The twin of <c>ShadowConstants</c> in <c>ShadowMaps/Shadows.slang</c>: what the pass of the surfaces' shadows reads
/// of the shadow maps.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct ShadowConstants
{
    public GpuSampler Sampler;

    /// <summary>
    /// A <see cref="GpuShadowLight"/> row for each clustered light, by its index.
    /// </summary>
    public GpuBuffer Lights;
}
