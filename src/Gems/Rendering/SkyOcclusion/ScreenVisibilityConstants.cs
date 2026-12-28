using System.Runtime.InteropServices;
using Magic.Graphics.Api;

namespace Magic.SkyOcclusion;

/// <summary>
/// The twin of <c>ScreenVisibilityConstants</c> in <c>SkyOcclusion/ScreenVisibility.slang</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct ScreenVisibilityConstants
{
    public GpuBuffer View;
    public GpuTexture Depth;
    public GpuBuffer Occlusion;
    public GpuTexture Output;
    public GpuTexture Normal;
    public GpuBuffer Layers;
}
