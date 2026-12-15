using System.Runtime.InteropServices;

namespace Magic.Graphics.Output;

/// <summary>
/// The twin of <c>OutputConstants</c> in <c>Core/Output.slang</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct OutputConstants
{
    public uint Source;
    public uint Sampler;
    public uint Mode;
    public float Near;
    public float DepthFar;
    public uint Pad0;
    public uint Pad1;
    public uint Pad2;
}
