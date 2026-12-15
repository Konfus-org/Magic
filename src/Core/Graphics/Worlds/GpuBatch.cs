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
    /// The batch's first slot in each list: the instances of the batches before it, so that each batch has a slot for
    /// each of its instances.
    /// </summary>
    public uint FirstSlot;
}
