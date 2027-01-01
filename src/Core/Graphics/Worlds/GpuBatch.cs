using System.Runtime.InteropServices;

namespace Magic.Graphics.Worlds;

// The twin of GpuBatch in World/World.slang: where a batch's draws go, its phase, and where its kept
// instances go in each list's slots.
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct GpuBatch
{
    public uint FirstDraw;
    public uint MaxDraws;

    // The BatchPhase of the batch.
    public uint Phase;

    // Half the batch's first slot in each list: the instances of the batches before it.
    // The culling gives each instance two slots, one for each draw of its cross-fade.
    public uint FirstSlot;
}
