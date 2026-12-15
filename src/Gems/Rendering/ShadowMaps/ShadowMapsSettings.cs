using System.ComponentModel;
using Magic.Projects;

namespace Magic.ShadowMaps;

/// <summary>
/// The sizes of the shadow maps, the reach of the sun's shadow and how many lights have a map. The defaults are
/// Bevy's, but for the sizes of the maps and the reach of the sun's shadow.
/// </summary>
[Category("ShadowMaps")]
public sealed class ShadowMapsSettings : ISettings
{
    /// <summary>
    /// Texels along an edge of the second cascade of the sun and of each spot light's map, as Bevy's
    /// <c>DirectionalLightShadowMap</c>. The first cascade has two times as many, and the later cascades and the far
    /// caster maps have fewer (<see cref="Renderer"/>). A power of two keeps the cascades stable as the camera moves.
    /// Bevy's default is 2048: 1024 draws the cascades in half the time, and the penumbra filter hides the larger
    /// texels of each cascade but the first.
    /// </summary>
    public int DirectionalShadowMapSize { get; set; } = 1024;

    /// <summary>
    /// Texels along an edge of each of the six faces of a point light's cube, as Bevy's <c>PointLightShadowMap</c>.
    /// Bevy's default is 1024: the taps of a soft shadow read a map of 512 faster, and the penumbra filter hides the
    /// larger texels.
    /// </summary>
    public int PointShadowMapSize { get; set; } = 512;

    /// <summary>
    /// Metres from the camera to the far bound of the last cascade. Farther surfaces are not shadowed.
    /// </summary>
    public float MaximumDistance { get; set; } = 1000;

    /// <summary>
    /// The point and rect lights that cast shadows with a map, in the order of the world's lights. The others are
    /// unshadowed. Each has six faces.
    /// </summary>
    public int MaxPointLightShadowMaps { get; set; } = 4;

    /// <summary>
    /// The spot lights that cast shadows with a map, in the order of the world's lights. The others are unshadowed.
    /// </summary>
    public int MaxSpotLightShadowMaps { get; set; } = 8;
}
