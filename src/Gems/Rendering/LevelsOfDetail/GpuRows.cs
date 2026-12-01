using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Magic.ForwardRendering;

namespace Magic.LevelsOfDetail;

/// <summary>
/// The twin of <c>GpuMeshLods</c> in <c>GpuCulling/Cull.slang</c>: the levels of detail of one mesh, as
/// <see cref="MeshLods"/> describes them.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct GpuMeshLods
{
    public uint LevelCount;

    /// <summary>
    /// Always 0, and not read: an impostor gem's table picks the impostors.
    /// </summary>
    public float ImpostorDistance;

    public uint Pad0;

    public uint Pad1;

    public GpuLevels Levels;
}

/// <summary>
/// The <see cref="MeshLods.MaxLevels"/> levels of a <see cref="GpuMeshLods"/>, the first <c>LevelCount</c> of them
/// used.
/// </summary>
[InlineArray(MeshLods.MaxLevels)]
internal struct GpuLevels
{
    private GpuLevel _first;
}

/// <summary>
/// One level of a <see cref="GpuMeshLods"/>: its range of <see cref="MeshLods.Indices"/>, and its error in the mesh's
/// metres.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct GpuLevel
{
    public uint FirstIndex;

    public uint IndexCount;

    public float Error;

    public uint Pad;
}

/// <summary>
/// The twin of <c>CopyIndicesConstants</c> in <c>LevelsOfDetail/CopyIndices.slang</c>: the heap ids of the two pools.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct CopyIndicesConstants
{
    public uint Source;

    public uint Destination;
}
