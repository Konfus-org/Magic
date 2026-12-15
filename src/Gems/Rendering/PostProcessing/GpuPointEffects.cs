using System.Runtime.InteropServices;

namespace Magic.PostProcessing;

/// <summary>
/// The twin of <c>GpuPointEffects</c> in <c>Effect/IPointEffect.slang</c>: the rows of one point effect that a view
/// sees, in order of priority.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public record struct GpuPointEffects
{
    public uint Rows;
    public uint First;
    public uint Count;
}
