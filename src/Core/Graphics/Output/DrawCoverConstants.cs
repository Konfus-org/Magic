using System.Numerics;
using System.Runtime.InteropServices;

namespace Magic.Graphics.Output;

// The twin of DrawCoverConstants in Core/Output.slang.
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct DrawCoverConstants
{
    public Vector4 Color;
}
