using System.Collections.Immutable;
using System.ComponentModel;
using Magic.Assets;
using Magic.Configuration;

namespace Magic.PostEffects;

/// <summary>
/// How the bloom's levels mix, as Bevy's <c>BloomCompositeMode</c>.
/// </summary>
public enum BloomCompositeMode : byte
{
    /// <summary>
    /// Each level blends over the level above it, so the bloom adds no light.
    /// </summary>
    EnergyConserving,

    /// <summary>
    /// Each level adds to the level above it, so the picture gets brighter. Use it with a threshold.
    /// </summary>
    Additive,
}

/// <summary>
/// The eye's adaptation, the bloom and the tonemap, with Bevy's defaults: <c>AutoExposure::default()</c> and
/// <c>Bloom::NATURAL</c>.
/// </summary>
[Category("PostEffects")]
public sealed class PostEffectsSettings : ISettings
{
    /// <summary>
    /// The lowest light that the eye meters, in stops of the exposed light (log2). Darker pixels do not count.
    /// </summary>
    /// <remarks>
    /// The default is Bevy's -8: with the camera at EV100 9.7, a light of about 3.9 nits. A room that only its fire and
    /// the ambient floor light is darker than that, so facing away from its windows the eye meters almost nothing and
    /// the room is near black, until a gem makes bounce light. A limit of -12 lifted such a room, but it failed many
    /// visual tests: the brighter dark rooms showed far more grain and contrast than Blender Cycles, day and night.
    /// </remarks>
    public float AutoExposureMinEv { get; set; } = -8;

    /// <summary>
    /// The highest light that the eye meters, in stops of the exposed light (log2). Brighter pixels count as this
    /// value. Bevy's default is 8.
    /// </summary>
    public float AutoExposureMaxEv { get; set; } = 8;

    /// <summary>
    /// The part of the darkest pixels, 0 to 1, that the eye does not meter, so that shadows do not overexpose the
    /// picture.
    /// </summary>
    public float AutoExposureFilterLow { get; set; } = 0.1f;

    /// <summary>
    /// The part of the pixels, 0 to 1, below which the eye meters, so that bright highlights do not underexpose the
    /// picture.
    /// </summary>
    public float AutoExposureFilterHigh { get; set; } = 0.9f;

    /// <summary>
    /// Stops per second at which the eye adapts from a dark scene to a bright one.
    /// </summary>
    public float AutoExposureSpeedBrighten { get; set; } = 3;

    /// <summary>
    /// Stops per second at which the eye adapts from a bright scene to a dark one.
    /// </summary>
    public float AutoExposureSpeedDarken { get; set; } = 1;

    /// <summary>
    /// Stops from the target exposure at which the adaptation changes from a steady speed to an exponential approach.
    /// It stops the exposure from shaking when the target changes a little each frame.
    /// </summary>
    public float AutoExposureTransitionDistance { get; set; } = 1.5f;

    /// <summary>
    /// The stops that the eye adds to its exposure for each metered light: keys in order of their light, where At is
    /// the metered light in stops (log2) and Value is the stops to add, joined by straight lines. Empty adds nothing,
    /// as Bevy's default curve, which makes the mean light 1 and the picture pale.
    /// </summary>
    /// <remarks>
    /// The default adds -2.5 stops at each light: the mean light becomes 0.18, the middle grey that a camera's light
    /// meter is set to and that AgX keeps in the middle of the display.
    /// </remarks>
    public ImmutableArray<CurveKey> AutoExposureCompensation { get; set; } = [new(-8, -2.5f), new(8, -2.5f)];

    /// <summary>
    /// How likely bright light is to scatter into the bloom, 0 to 1. 0 has no bloom. To make a surface glow, make its
    /// emission brighter, not this.
    /// </summary>
    /// <remarks>
    /// The bloom's defaults are Bevy's <c>Bloom::OLD_SCHOOL</c>: a threshold of 0.6 with a softness of 0.2, added to
    /// the picture at 0.05. Bevy's <c>NATURAL</c> default blooms all light, so a bright doorway seen from a dark room
    /// veiled the whole room.
    /// </remarks>
    public float BloomIntensity { get; set; } = 0.05f;

    /// <summary>
    /// How much more the widest bloom scatters than the base intensity, 0 to 1.
    /// </summary>
    public float BloomLowFrequencyBoost { get; set; } = 0.7f;

    /// <summary>
    /// How much the levels next to the widest share the boost, 0 to 1: 0 blends linearly, 1 gives each level but the
    /// first the full boost.
    /// </summary>
    public float BloomLowFrequencyBoostCurvature { get; set; } = 0.95f;

    /// <summary>
    /// How wide the bloom scatters, 0 to 1: 1 is up to 90 degrees, 0 is no scatter.
    /// </summary>
    public float BloomHighPassFrequency { get; set; } = 1;

    /// <summary>
    /// The brightness below which light does not bloom, in the light after the auto exposure, where middle grey is
    /// 0.18: the default 0.6 blooms only light more than about three times middle grey, in a dark room as in the sun.
    /// 0 lets all light bloom. A threshold needs the additive composite mode.
    /// </summary>
    public float BloomThreshold { get; set; } = 0.6f;

    /// <summary>
    /// How softly the threshold starts, 0 to 1: 0 is a hard edge.
    /// </summary>
    public float BloomThresholdSoftness { get; set; } = 0.2f;

    /// <summary>
    /// How the bloom's levels mix.
    /// </summary>
    public BloomCompositeMode BloomCompositeMode { get; set; } = BloomCompositeMode.Additive;

    /// <summary>
    /// The height in texels of the bloom's largest level. Its width keeps the picture's shape.
    /// </summary>
    public int BloomMaxMipDimension { get; set; } = 512;

    /// <summary>
    /// True makes the darkest colour of the display eigengrau, #16161D: the dark grey that the eye sees with no
    /// light. No pixel is then pure black. It changes the display's colours only, and adds no light to the scene.
    /// </summary>
    public bool HasBlackLevel { get; set; } = true;
}
