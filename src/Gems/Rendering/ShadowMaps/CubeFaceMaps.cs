using System.Runtime.CompilerServices;
using Magic.Graphics.Api;
using Magic.Graphics.Views;

namespace Magic.ShadowMaps;

/// <summary>
/// The map of each face of a cube.
/// </summary>
[InlineArray(CubeFaces.Count)]
internal struct CubeFaceMaps
{
    private GpuTexture _first;
}
