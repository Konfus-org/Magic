using System.Runtime.InteropServices;
using Magic.Graphics.Api;

namespace Magic.DeferredRendering.Culling;

/// <summary>
/// The twin of <c>ReceiverMaskConstants</c> in <c>DeferredRendering/Culling/ReceiverMask.slang</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct ReceiverMaskConstants
{
    public GpuBuffer View;
    public GpuTexture Depth;
    public GpuBuffer ClipFromWorld;
    public GpuBuffer GpuViews;
    public uint GpuViewCount;
    public GpuBuffer Masks;
    public uint ViewCount;
    public uint PixelStep;
}
