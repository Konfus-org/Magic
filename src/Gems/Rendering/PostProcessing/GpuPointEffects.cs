using System.Runtime.InteropServices;
using Magic.Graphics.Api;

namespace Magic.PostProcessing;

/// <summary>
/// The twin of <c>GpuPointEffects</c> in <c>PostProcessing/Effect/IPointEffect.slang</c>: the rows of one point
/// effect that a view sees, in order of priority.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public record struct GpuPointEffects
{
    public GpuBuffer Rows;
    public uint First;
    public uint Count;
}
