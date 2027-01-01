using System.Runtime.InteropServices;

namespace Magic.Graphics.Worlds;

// The twin of WorldConstants in World/World.slang.
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct WorldConstants
{
    public uint Vertices;
    public uint Meshes;
    public uint Instances;
    public uint Materials;
    public uint Failures;
}
