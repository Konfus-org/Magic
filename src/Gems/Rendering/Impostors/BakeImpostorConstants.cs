using System.Runtime.InteropServices;
using Magic.Graphics.Api;

namespace Magic.Impostors;

/// <summary>
/// The twin of <c>BakeImpostorConstants</c> in <c>Impostors/Bake.slang</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct BakeImpostorConstants
{
    public GpuBuffer View;
    public GpuBuffer World;
    public uint Instance;
    public uint Frames;
}
