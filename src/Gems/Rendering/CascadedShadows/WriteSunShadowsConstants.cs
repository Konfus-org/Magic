using System.Runtime.InteropServices;
using Magic.DeferredRendering;
using Magic.Graphics.Graph;

namespace Magic.CascadedShadows;

/// <summary>
/// The twin of <c>WriteSunShadowsConstants</c> in <c>CascadedShadows/SunShadows.slang</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct WriteSunShadowsConstants
{
    public uint View;
    public uint Depth;
    public uint Normal;
    public uint Layers;
    public uint Cascades;
    public GpuDirectionalLight Sun;
    public ImageRef DirectionalVisibility;

    /// <summary>
    /// The sun's screen-space shadow (<see cref="ScreenSpaceShadows"/>) at the opaque surfaces; 0 for none.
    /// </summary>
    public uint ScreenSpaceShadow;
}
