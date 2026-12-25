namespace Magic.ShadowMaps;

/// <summary>
/// The sizes of the shadow maps of the point, spot and rect lights of the maps.
/// </summary>
public sealed class ShadowMapsSettings
{
    /// <summary>
    /// Texels along an edge of each spot light's map.
    /// </summary>
    /// <remarks>
    /// The spot lights of Bevy v0.20.1 (https://github.com/bevyengine/bevy) take the size of
    /// <c>DirectionalLightShadowMap</c>, whose default is 2048: 768 draws the maps in about a third of the time, and
    /// the penumbra filter hides the larger texels.
    /// </remarks>
    public int SpotMapSize { get; set; } = 768;

    /// <summary>
    /// Texels along an edge of each of the six faces of a point light's cube, as Bevy's <c>PointLightShadowMap</c>.
    /// </summary>
    /// <remarks>
    /// The default of Bevy v0.20.1 (https://github.com/bevyengine/bevy) is 1024: the taps of a soft shadow read a map
    /// of 512 faster, and the penumbra filter hides the larger texels.
    /// </remarks>
    public int PointMapSize { get; set; } = 512;
}
