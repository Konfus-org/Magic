namespace Magic.CascadedShadows;

/// <summary>
/// The size of the maps of the sun's cascades, the reach of the sun's shadow and its screen-space shadow.
/// </summary>
/// <remarks>
/// The defaults are those of Bevy v0.20.1 (https://github.com/bevyengine/bevy), but for the size of the maps and the
/// reach of the sun's shadow.
/// </remarks>
public sealed class CascadedShadowsSettings
{
    /// <summary>
    /// Texels along an edge of the second cascade of the sun, as Bevy's <c>DirectionalLightShadowMap</c>.
    /// </summary>
    /// <remarks>
    /// The first cascade has two times as many, and the later cascades have fewer (<see cref="Renderer"/>). The default
    /// of Bevy v0.20.1 (https://github.com/bevyengine/bevy) is 2048: 768 draws the cascades in about a third of the
    /// time, and the 13-tap filter of the sun's shadow (Castano's, Bevy's <c>ShadowFilteringMethod::Gaussian</c>) blurs
    /// the larger texels. The sun has no soft penumbra. At 512, the edge of a sun patch on the cabin's floor showed the
    /// texels as steps.
    /// </remarks>
    public int DirectionalMapSize { get; set; } = 768;

    /// <summary>
    /// Metres from the camera to the far bound of the last cascade.
    /// </summary>
    /// <remarks>
    /// Farther surfaces are not shadowed.
    /// </remarks>
    public float MaximumDistance { get; set; } = 1000;

    /// <summary>
    /// Whether the sun's shadow adds Bend Studio's screen-space shadow, which marches the depth of the view towards
    /// the sun.
    /// </summary>
    /// <remarks>
    /// It draws the shadows that are smaller than a texel of the cascades, such as the shade under each row of needles
    /// of a far tree.
    /// </remarks>
    public bool ScreenSpace { get; set; } = true;
}
