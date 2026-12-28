using System.Runtime.InteropServices;
using Magic.DeferredRendering;
using Magic.Graphics.Api;
using Magic.Graphics.Graph;

namespace Magic.CascadedShadows;

/// <summary>
/// The twin of <c>WriteSunShadowsConstants</c> in <c>CascadedShadows/SunShadows.slang</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct WriteSunShadowsConstants
{
    public GpuBuffer View;
    public GpuTexture Depth;
    public GpuTexture Normal;
    public GpuBuffer Layers;
    public GpuBuffer Cascades;
    public GpuDirectionalLight Sun;
    public ImageRef DirectionalVisibility;

    /// <summary>
    /// The sun's screen-space shadow (<see cref="ScreenSpaceShadows"/>) at the opaque surfaces; 0 for none.
    /// </summary>
    public GpuTexture ScreenSpaceShadow;
}
