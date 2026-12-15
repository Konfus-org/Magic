using System.Runtime.CompilerServices;
using Magic.Graphics.Api;

namespace Magic.ShadowMaps;

/// <summary>
/// The view row of each far caster map, which the GPU writes.
/// </summary>
[InlineArray(Renderer.FarCasterMapCount)]
internal struct FarCasterViewRows
{
    private GpuBuffer _first;
}
