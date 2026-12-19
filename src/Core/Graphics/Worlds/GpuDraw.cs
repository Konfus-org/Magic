using System.Runtime.InteropServices;

namespace Magic.Graphics.Worlds;

/// <summary>
/// The twin of <c>GpuDraw</c> in <c>World/World.slang</c>: the mesh and the level of detail of one draw of the world.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct GpuDraw
{
    /// <summary>
    /// The index of the mesh.
    /// </summary>
    public uint Mesh;

    /// <summary>
    /// The level of detail of the mesh, from 0, the mesh's own indices.
    /// </summary>
    public uint Level;
}
