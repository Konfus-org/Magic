using System.Runtime.InteropServices;

namespace Magic.Impostors;

/// <summary>
/// The twin of <c>BakeConstants</c> in <c>Impostors/Bake.slang</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct BakeConstants
{
    public uint View;
    public uint Scene;
    public uint Instance;
    public uint Frames;
    public uint IsFullSphere;
    public uint Pad0;
    public uint Pad1;
    public uint Pad2;
}

/// <summary>
/// The twin of <c>GpuImpostor</c> in <c>ForwardRendering/ImpostorRow.slang</c>: a mesh's atlases and their grid.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct GpuImpostor
{
    public uint Albedo;
    public uint NormalDepth;
    public uint Orm;
    public uint Sampler;
    public uint Frames;

    /// <summary>
    /// The texels along each side of a view; 0 for no impostor.
    /// </summary>
    public float FrameTexels;

    public uint Pad0;
    public uint Pad1;
}
