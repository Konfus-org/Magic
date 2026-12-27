using System.Runtime.InteropServices;

namespace Magic.DeferredRendering.Culling;

/// <summary>
/// The twin of <c>GpuMeshLevel</c> in <c>DeferredRendering/Culling/MeshLevels.slang</c>: one level of a mesh, its
/// range of <see cref="Graphics.Worlds.GpuWorld.Indices"/> and its error in the mesh's metres.
/// </summary>
/// <remarks>
/// A mesh has <see cref="Graphics.Worlds.GpuWorld.MaxLevels"/> rows in <see cref="MeshLevels.Levels"/>.
/// </remarks>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public record struct GpuMeshLevel
{
    public uint FirstIndex;

    public uint IndexCount;

    public float Error;

    /// <summary>
    /// How many levels the mesh has, in the row of its level 0; 0 in its other rows.
    /// </summary>
    public uint LevelCount;
}
