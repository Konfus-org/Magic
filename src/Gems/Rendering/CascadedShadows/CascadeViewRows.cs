using System.Runtime.CompilerServices;
using Magic.Graphics.Api;

namespace Magic.CascadedShadows;

/// <summary>
/// The view row of each cascade's map, which the GPU writes.
/// </summary>
[InlineArray(Renderer.CascadeCount)]
internal struct CascadeViewRows
{
    private GpuBuffer _first;
}
