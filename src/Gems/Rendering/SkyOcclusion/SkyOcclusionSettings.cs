using System.ComponentModel;
using Magic.Configuration;

namespace Magic.SkyOcclusion;

/// <summary>
/// The map of the heights from above. The talk that the gem comes from gives no numbers, so these are Magic's.
/// </summary>
[Category("SkyOcclusion")]
public sealed class SkyOcclusionSettings : ISettings
{
    /// <summary>
    /// The metres that the map covers along x and along z, centred on the camera. Past it, every point sees the sky.
    /// </summary>
    public float Extent { get; set; } = 128;

    /// <summary>
    /// The texels along each side of the map. A power of two. At 1024 over 128 m a texel is 0.125 m, so the talk's 7x7
    /// blur reaches 0.375 m: a roof over a room of 2 m still covers its walls, where 512 blurred the roof's height down
    /// at the walls and let the sky in.
    /// </summary>
    public int Size { get; set; } = 1024;
}
