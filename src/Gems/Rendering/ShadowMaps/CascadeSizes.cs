using System.Runtime.CompilerServices;

namespace Magic.ShadowMaps;

/// <summary>
/// The texels along an edge of each cascade's map.
/// </summary>
[InlineArray(Renderer.CascadeCount)]
internal struct CascadeSizes
{
    private float _first;
}
