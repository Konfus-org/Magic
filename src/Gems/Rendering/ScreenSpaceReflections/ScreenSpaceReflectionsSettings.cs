using System.ComponentModel;
using Magic.Configuration;

namespace Magic.ScreenSpaceReflections;

/// <summary>
/// Bevy's <c>ScreenSpaceReflections</c> component, with its defaults (from h3r2tic's raymarch gist).
/// </summary>
[Category("ScreenSpaceReflections")]
public sealed class ScreenSpaceReflectionsSettings : ISettings
{
    /// <summary>
    /// The perceptual roughness at which the reflections begin to appear.
    /// </summary>
    public float MinPerceptualRoughness { get; set; } = 0.08f;

    /// <summary>
    /// The perceptual roughness at which the reflections are fully active.
    /// </summary>
    public float MinPerceptualRoughnessFullyActive { get; set; } = 0.12f;

    /// <summary>
    /// The perceptual roughness at which the reflections begin to fade out.
    /// </summary>
    public float MaxPerceptualRoughnessStartsToFade { get; set; } = 0.55f;

    /// <summary>
    /// The perceptual roughness at which the reflections are no longer active.
    /// </summary>
    public float MaxPerceptualRoughness { get; set; } = 0.6f;

    /// <summary>
    /// The metres of thickness that the march takes each fragment of the depth buffer to have.
    /// </summary>
    public float Thickness { get; set; } = 0.25f;

    /// <summary>
    /// The steps taken at regular intervals to find a first hit. Not 0.
    /// </summary>
    public int LinearSteps { get; set; } = 10;

    /// <summary>
    /// The exponent of the linear steps: 1 is equidistant, and more puts more of them near the surface.
    /// </summary>
    public float LinearMarchExponent { get; set; } = 1;

    /// <summary>
    /// The steps of the bisection that narrows a hit down.
    /// </summary>
    public int BisectionSteps { get; set; } = 5;

    /// <summary>
    /// Whether the secant method refines a hit.
    /// </summary>
    public bool UseSecant { get; set; } = true;

    /// <summary>
    /// The part of the screen from its edge at which the reflections are no longer active; 0 for none.
    /// </summary>
    public float EdgeFadeoutNoLongerActive { get; set; }

    /// <summary>
    /// The part of the screen from its edge at which the reflections are fully active.
    /// </summary>
    public float EdgeFadeoutFullyActive { get; set; }
}
