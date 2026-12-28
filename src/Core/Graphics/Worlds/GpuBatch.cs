using System.Runtime.InteropServices;

namespace Magic.Graphics.Worlds;

/// <summary>
/// The twin of <c>GpuBatch</c> in <c>World/World.slang</c>: where a batch's draws go, its phase, and where its kept
/// instances go in each list's slots.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct GpuBatch
{
    public uint FirstDraw;
    public uint MaxDraws;

    /// <summary>
    /// The <see cref="BatchPhase"/> of the batch.
    /// </summary>
    public uint Phase;

    /// <summary>
    /// Half the batch's first slot in each list: the instances of the batches before it.
    /// </summary>
    /// <remarks>
    /// The culling gives each instance two slots, one for each draw of its cross-fade.
    /// </remarks>
    public uint FirstSlot;
}
