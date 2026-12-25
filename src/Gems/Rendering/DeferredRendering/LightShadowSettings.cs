namespace Magic.DeferredRendering;

/// <summary>
/// How many lights have a shadow map.
/// </summary>
public sealed class LightShadowSettings
{
    /// <summary>
    /// The point and rect lights that cast shadows with a map, in the order of the world's lights.
    /// </summary>
    /// <remarks>
    /// Each map has six faces. The other lights are unshadowed. The light rows (<c>LightRows</c>) and the shadow maps
    /// gem both read this value, so a light without a map has no shadow flag, and takes none of the channels of the
    /// shading's visibility.
    /// </remarks>
    public int MaxPointMaps { get; set; } = 4;

    /// <summary>
    /// The spot lights that cast shadows with a map, in the order of the world's lights.
    /// </summary>
    /// <remarks>
    /// The other lights are unshadowed.
    /// </remarks>
    public int MaxSpotMaps { get; set; } = 8;
}
