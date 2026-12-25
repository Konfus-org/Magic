using System.Runtime.InteropServices;

namespace Magic.DeferredRendering.Culling;

/// <summary>
/// The twin of <c>GpuMeshLod</c> in <c>Culling/MeshLods.slang</c>: one level of a mesh, its range of
/// <see cref="Graphics.Worlds.GpuWorld.Indices"/> and its error in the mesh's metres.
/// </summary>
/// <remarks>
/// A mesh has <see cref="Graphics.Worlds.GpuWorld.MaxLevels"/> rows in <see cref="MeshLods.Levels"/>.
/// </remarks>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public record struct GpuMeshLod
{
    public uint FirstIndex;

    public uint IndexCount;

    public float Error;

    /// <summary>
    /// How many levels the mesh has, in the row of its level 0; 0 in its other rows.
    /// </summary>
    public uint LevelCount;
}
