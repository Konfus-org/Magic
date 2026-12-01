using System.ComponentModel;
using Magic.Configuration;

namespace Magic.Upscaling;

/// <summary>
/// AMD's <c>FfxFsr2QualityMode</c>: how much smaller than the output the world draws.
/// </summary>
public enum UpscalingQuality : byte
{
    /// <summary>
    /// 1.5 times smaller on each axis.
    /// </summary>
    Quality,

    /// <summary>
    /// 1.7 times smaller on each axis.
    /// </summary>
    Balanced,

    /// <summary>
    /// 2 times smaller on each axis.
    /// </summary>
    Performance,

    /// <summary>
    /// 3 times smaller on each axis.
    /// </summary>
    UltraPerformance,
}

/// <summary>
/// The quality mode and the sharpness of FSR2.
/// </summary>
[Category("Upscaling")]
public sealed class UpscalingSettings : ISettings
{
    /// <summary>
    /// How much smaller than the output the world draws, as FSR2's quality modes.
    /// </summary>
    public UpscalingQuality Quality { get; set; } = UpscalingQuality.Quality;

    /// <summary>
    /// The RCAS sharpening of the upscaled picture, 0 to 1, as FSR2's <c>sharpness</c>: 0 is the least and 1 the most.
    /// </summary>
    public float Sharpness { get; set; } = 0.8f;
}
