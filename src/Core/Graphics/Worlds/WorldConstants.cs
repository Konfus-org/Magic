using System.Runtime.InteropServices;

namespace Magic.Graphics.Worlds;

/// <summary>
/// The twin of <c>WorldConstants</c> in <c>World/World.slang</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct WorldConstants
{
    public uint Vertices;
    public uint Indices;
    public uint Meshes;
    public uint Instances;
    public uint Materials;
    public uint InstanceCount;
    public uint FrameCount;
    public uint Failures;
    public uint Pad0;
    public uint Pad1;
    public uint Pad2;
    public uint Pad3;
}
