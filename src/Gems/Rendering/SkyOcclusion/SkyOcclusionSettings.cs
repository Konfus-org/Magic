using Magic.Setting;

namespace Magic.SkyOcclusion;

/// <summary>
/// The map of the heights from above, and the metres that its tests use.
/// </summary>
/// <remarks>
/// The talk that the gem comes from gives no numbers, so these are Magic's.
/// </remarks>
public sealed class SkyOcclusionSettings
{
    /// <summary>
    /// The metres that the map covers along x and along z, centered on the camera.
    /// </summary>
    /// <remarks>
    /// Past it, every point sees the sky. Less than 1 counts as 1.
    /// </remarks>
    public float Extent { get; set; } = 128;

    /// <summary>
    /// The texels along each side of the map, a power of two from 8 to 8192.
    /// </summary>
    /// <remarks>
    /// Another number is rounded up to the next power of two in that range. At 1024 over 128 m a
    /// texel is 0.125 m, so the talk's 7x7 blur reaches 0.375 m: a roof over a room of 2 m still covers its walls,
    /// where 512 blurred the roof's height down at the walls and let the sky in.
    /// </remarks>
    public int Size { get; set; } = 1024;

    /// <summary>
    /// The metres over the camera at which the view from above starts.
    /// </summary>
    /// <remarks>
    /// What is higher is drawn at that height.
    /// </remarks>
    [Restart]
    public float HeightAbove { get; set; } = 100;

    /// <summary>
    /// The metres from the top of the view from above to its bottom.
    /// </summary>
    [Restart]
    public float HeightRange { get; set; } = 400;

    /// <summary>
    /// The metres that the camera moves from where the map was last drawn before the map is drawn again.
    /// </summary>
    [Restart]
    public float RedrawDistance { get; set; } = 16;

    /// <summary>
    /// The metres along the XY of a porous point's normal (world x and z) at which the height over it is read.
    /// </summary>
    /// <remarks>
    /// The talk offsets the sample by the normal's XY in the same way. Keep it well under the size of a room.
    /// </remarks>
    [Restart]
    public float NormalOffset { get; set; } = 1;

    /// <summary>
    /// The least metres over which the sky of a porous point fades in.
    /// </summary>
    /// <remarks>
    /// The fade goes from the height of the solid surfaces under the point up to the height of what covers it.
    /// </remarks>
    [Restart]
    public float Falloff { get; set; } = 0.25f;

    /// <summary>
    /// The metres under the top of a cover, before the blur, within which a point still counts as that top.
    /// </summary>
    /// <remarks>
    /// Keep it under the thickness of the thinnest roof and over the error of a top surface in the map.
    /// </remarks>
    [Restart]
    public float UnderBias { get; set; } = 0.06f;

    /// <summary>
    /// The metres from a solid point to the last step of its march.
    /// </summary>
    /// <remarks>
    /// What is farther hides no sky, and a cover that does not end within it hides the sky whole. The march reaches one
    /// texel or more.
    /// </remarks>
    [Restart]
    public float HorizonReach { get; set; } = 16;

    /// <summary>
    /// The least y of the normal of a surface whose own slope the cover test follows.
    /// </summary>
    /// <remarks>
    /// 0.5 is a slope of 60 degrees.
    /// </remarks>
    [Restart]
    public float MinOwnSlopeUp { get; set; } = 0.5f;
}
