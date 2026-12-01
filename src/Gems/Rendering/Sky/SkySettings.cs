using System.ComponentModel;
using Magic.Configuration;

namespace Magic.Sky;

/// <summary>
/// How finely the sky is drawn in all directions.
/// </summary>
[Category("Sky")]
public sealed class SkySettings : ISettings
{
    /// <summary>
    /// Texels along an edge of a face of the sky cube: a power of two from 64 to 4096. A value between two powers of
    /// two takes the larger. The sky's light is filtered from it, so a larger cube costs more each time the sky changes.
    /// </summary>
    public int CubeFaceSize { get; set; } = 256;
}
