using System.Runtime.InteropServices;
using Magic.Graphics.Api;

namespace Magic.Impostors;

/// <summary>
/// The twin of <c>GpuImpostor</c> in <c>Impostors/Draw.slang</c>: a mesh's atlases and their grid.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct GpuImpostor
{
    public GpuTexture Albedo;
    public GpuTexture Normal;
    public GpuTexture Orm;
    public GpuSampler Sampler;
    public uint Frames;

    /// <summary>
    /// The texels along each side of a view; 0 for no impostor.
    /// </summary>
    public float FrameTexels;

    public GpuTexture Depth;
    public uint Pad1;
}
