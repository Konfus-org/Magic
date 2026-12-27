using System.Runtime.CompilerServices;
using Magic.Graphics.Api;

namespace Magic.DeferredRendering;

/// <summary>
/// The heap ids of the textures of the specular map's levels: <c>ENVIRONMENT_MAP_MAX_LEVELS</c> of
/// <c>DeferredRendering/EnvironmentLight.slang</c>.
/// </summary>
[InlineArray(13)]
internal struct SpecularLevels
{
    private GpuTexture _first;
}
