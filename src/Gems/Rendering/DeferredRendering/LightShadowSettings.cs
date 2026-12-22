namespace Magic.DeferredRendering;

/// <summary>
/// How many lights have a shadow map.
/// </summary>
public sealed class LightShadowSettings
{
    /// <summary>
    /// The point and rect lights that cast shadows with a map, in the order of the world's lights. The others are
    /// unshadowed. Each has six faces. The light rows (<c>LightRows</c>) and the shadow maps gem both read it, so a light
    /// without a map has no shadow flag, and takes none of the channels of the shading's visibility.
    /// </summary>
    public int MaxPointMaps { get; set; } = 4;

    /// <summary>
    /// The spot lights that cast shadows with a map, in the order of the world's lights. The others are unshadowed.
    /// </summary>
    public int MaxSpotMaps { get; set; } = 8;
}
