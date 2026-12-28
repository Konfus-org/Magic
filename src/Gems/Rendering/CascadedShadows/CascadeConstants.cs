using System.Runtime.InteropServices;
using Magic.DeferredRendering.Culling;
using Magic.Graphics.Api;

namespace Magic.CascadedShadows;

/// <summary>
/// The twin of <c>CascadeConstants</c> in <c>CascadedShadows/Cascades.slang</c>: what the pass of the sun's shadow
/// reads of the cascades.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct CascadeConstants
{
    public CascadeMaps Cascades;
    public GpuSampler Sampler;

    /// <summary>
    /// The <see cref="GpuCullView"/> rows of the sun's views.
    /// </summary>
    /// <remarks>
    /// The rows fitted in this frame come first, then the rows that the kept maps were drawn with. Each has this
    /// frame's far bound in <see cref="GpuCullView.Extra"/>.
    /// </remarks>
    public GpuBuffer FittedViews;

    /// <summary>
    /// How many rows <see cref="FittedViews"/> holds; 0 before the passes that fit them are ready, when the sun
    /// casts no shadow.
    /// </summary>
    public uint FittedCount;
}
