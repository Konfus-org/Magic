using System.Runtime.CompilerServices;
using Magic.Graphics.Api;

namespace Magic.CascadedShadows;

/// <summary>
/// The map of each cascade, as many as <c>MAX_CASCADES_PER_LIGHT</c>.
/// </summary>
[InlineArray(Renderer.CascadeCount)]
internal struct CascadeMaps
{
    private GpuTexture _first;
}
