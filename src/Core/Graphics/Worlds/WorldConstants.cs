using System.Runtime.InteropServices;

namespace Magic.Graphics.Worlds;

/// <summary>
/// The twin of <c>WorldConstants</c> in <c>World/World.slang</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct WorldConstants
{
    public uint Vertices;
    public uint Meshes;
    public uint Instances;
    public uint Materials;
    public uint Failures;
}
