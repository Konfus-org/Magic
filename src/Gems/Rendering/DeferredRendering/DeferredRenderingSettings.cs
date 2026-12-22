using Magic.Projects;

namespace Magic.DeferredRendering;

/// <summary>
/// The level of detail that the culling picks, and how many lights have a shadow map.
/// </summary>
public sealed class DeferredRenderingSettings : ISettings<DeferredRenderingSettings>
{
    /// <inheritdoc/>
    public static SettingsKeys Keys { get; } =
        new("Rendering")
        {
            Categories = new Dictionary<string, string>
            {
                [nameof(MaxPointMaps)] = "Rendering.Shadows",
                [nameof(MaxSpotMaps)] = "Rendering.Shadows",
            },
        };

    /// <summary>
    /// The most pixels on screen that a level of detail may be off from its mesh. A larger value picks coarser levels
    /// nearer the camera.
    /// </summary>
    /// <remarks>
    /// A mesh with many small triangles can draw a level whose error is more than this value: the culling also takes a
    /// coarser level while a level has more triangles than its pixels can show. A mesh with a proxy does not take this
    /// rule.
    /// </remarks>
    public float DetailTolerance { get; set; } = 1;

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
