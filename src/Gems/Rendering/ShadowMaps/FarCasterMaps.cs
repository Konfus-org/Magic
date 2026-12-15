using System.Runtime.CompilerServices;
using Magic.Graphics.Api;

namespace Magic.ShadowMaps;

/// <summary>
/// The far caster map of each of the first cascades, as many as <c>FAR_CASTER_MAP_COUNT</c>.
/// </summary>
[InlineArray(Renderer.FarCasterMapCount)]
internal struct FarCasterMaps
{
    private GpuTexture _first;
}
