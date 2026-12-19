using System.ComponentModel;
using Magic.Projects;

namespace Magic.ShadowMaps;

/// <summary>
/// The sizes of the shadow maps of the point, spot and rect lights of the maps.
/// </summary>
[Category("ShadowMaps")]
public sealed class ShadowMapsSettings : ISettings
{
    /// <summary>
    /// Texels along an edge of each spot light's map. Bevy's spot lights take the size of
    /// <c>DirectionalLightShadowMap</c>, whose default is 2048: 768 draws the maps in about a third of the time, and
    /// the penumbra filter hides the larger texels.
    /// </summary>
    public int SpotShadowMapSize { get; set; } = 768;

    /// <summary>
    /// Texels along an edge of each of the six faces of a point light's cube, as Bevy's <c>PointLightShadowMap</c>.
    /// Bevy's default is 1024: the taps of a soft shadow read a map of 512 faster, and the penumbra filter hides the
    /// larger texels.
    /// </summary>
    public int PointShadowMapSize { get; set; } = 512;
}
