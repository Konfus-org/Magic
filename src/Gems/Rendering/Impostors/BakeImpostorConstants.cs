using System.Runtime.InteropServices;

namespace Magic.Impostors;

/// <summary>
/// The twin of <c>BakeImpostorConstants</c> in <c>Impostors/Bake.slang</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct BakeImpostorConstants
{
    public uint View;
    public uint World;
    public uint Instance;
    public uint Frames;
}
