using System.ComponentModel;
using Magic.Configuration;

namespace Magic.TemporalAntiAliasing;

/// <summary>
/// How the resolve blends each view's lit picture with its history.
/// </summary>
[Category("TemporalAntiAliasing")]
public sealed class TemporalAntiAliasingSettings : ISettings
{
    /// <summary>
    /// Counts the frames in each pixel's history and blends the lit picture in as one part of that count, so a pixel
    /// that came into view holds the mean of its frames. Off, the blend is Bevy's: a pixel with one frame of history
    /// takes a tenth of the next frame, and less of each frame after it.
    /// </summary>
    // PROTO: the switch that compares the two blends in one build.
    public bool IsHistoryCounted { get; set; } = true;
}
