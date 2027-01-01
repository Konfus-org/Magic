using System.Runtime.InteropServices;

namespace Magic.Graphics.Worlds;

// The twin of GpuDraw in World/World.slang: the mesh and the level of detail of one draw of the world.
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct GpuDraw
{
    // The index of the mesh.
    public uint Mesh;

    // The level of detail of the mesh, from 0, the mesh's own indices.
    public uint Level;
}
