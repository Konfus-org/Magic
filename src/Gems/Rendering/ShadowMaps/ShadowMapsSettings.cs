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
    /// <c>DirectionalLightShadowMap</c>. The first cascade has two times as many, and the later cascades have fewer
    /// (<see cref="Renderer"/>). Bevy's default is 2048: 768 draws the cascades in about a third of the time, and the
    /// penumbra filter hides the larger texels. At 512, the edge of a sun patch on the cabin's
    /// floor showed the texels as steps.
    /// </summary>
    public int DirectionalShadowMapSize { get; set; } = 768;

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

    /// <summary>
    /// Whether the sun's shadow adds Bend Studio's screen-space shadow, which marches the depth of the view towards
    /// the sun. It draws the shadows that are smaller than a texel of the cascades, such as the shade under each row of
    /// needles of a far tree.
    /// </summary>
    public bool ScreenSpaceShadows { get; set; } = true;
}
