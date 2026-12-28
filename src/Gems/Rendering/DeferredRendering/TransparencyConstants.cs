using System.Runtime.InteropServices;
using Magic.Graphics.Api;

namespace Magic.DeferredRendering;

/// <summary>
/// The twin of <c>TransparencyConstants</c> in <c>DeferredRendering/Layers.slang</c>: the transparency list of a view
/// and its layers, which the renderer fills and <see cref="GBuffer.Layers"/> holds.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct TransparencyConstants
{
    public uint Width;
    public uint Height;
    public uint RowCapacity;
    public uint TilesX;
    public GpuBuffer Heads;
    public GpuBuffer Rows;
    public GpuBuffer Counters;
    public GpuBuffer TileCounts;
    public GpuBuffer Tiles;
    public GpuBuffer Layers;
}
