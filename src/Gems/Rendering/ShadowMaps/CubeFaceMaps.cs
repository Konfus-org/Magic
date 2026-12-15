using System.Runtime.CompilerServices;
using Magic.Graphics.Api;

namespace Magic.ShadowMaps;

/// <summary>
/// The map of each face of a cube.
/// </summary>
[InlineArray(LightViews.CubeFaceCount)]
internal struct CubeFaceMaps
{
    private GpuTexture _first;
}
