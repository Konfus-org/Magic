using System.Runtime.InteropServices;

namespace Magic.Impostors;

/// <summary>
/// The twin of <c>GpuImpostor</c> in <c>Impostors/Draw.slang</c>: a mesh's atlases and their grid.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct GpuImpostor
{
    public uint Albedo;
    public uint Normal;
    public uint Orm;
    public uint Sampler;
    public uint Frames;

    /// <summary>
    /// The texels along each side of a view; 0 for no impostor.
    /// </summary>
    public float FrameTexels;

    public uint Depth;
    public uint Pad1;
}
