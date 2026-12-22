using Magic.Projects;

namespace Magic.SkyOcclusion;

/// <summary>
/// The map of the heights from above, and the metres that its tests use. The talk that the gem comes from gives no
/// numbers, so these are Magic's.
/// </summary>
public sealed class SkyOcclusionSettings : ISettings<SkyOcclusionSettings>
{
    /// <inheritdoc/>
    public static SettingsKeys Keys { get; } =
        new("Rendering.SkyOcclusion")
        {
            Restart =
            [
                nameof(HeightAbove),
                nameof(HeightRange),
                nameof(RedrawDistance),
                nameof(NormalOffset),
                nameof(Falloff),
                nameof(UnderBias),
                nameof(HorizonReach),
                nameof(OwnSlopeLeastUp),
            ],
        };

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

    /// <summary>
    /// The metres over the camera at which the view from above starts. What is higher is drawn at that height.
    /// </summary>
    public float HeightAbove { get; set; } = 100;

    /// <summary>
    /// The metres from the top of the view from above to its bottom.
    /// </summary>
    public float HeightRange { get; set; } = 400;

    /// <summary>
    /// The metres that the camera moves from where the map was last drawn before the map is drawn again.
    /// </summary>
    public float RedrawDistance { get; set; } = 16;

    /// <summary>
    /// The metres along the XY of a porous point's normal (world x and z) at which the height over it is read, as the
    /// talk offsets the sample by the normal's XY. Keep it well under the size of a room.
    /// </summary>
    public float NormalOffset { get; set; } = 1;

    /// <summary>
    /// The least metres over which the sky of a porous point fades in, from the height of the solid surfaces under it
    /// up to the height of what covers it.
    /// </summary>
    public float Falloff { get; set; } = 0.25f;

    /// <summary>
    /// The metres under the top of a cover, before the blur, within which a point still counts as that top. Keep it
    /// under the thickness of the thinnest roof and over the error of a top surface in the map.
    /// </summary>
    public float UnderBias { get; set; } = 0.06f;

    /// <summary>
    /// The metres from a solid point to the last step of its march: what is farther hides no sky, and a cover that
    /// does not end within it hides the sky whole. The march reaches one texel or more.
    /// </summary>
    public float HorizonReach { get; set; } = 16;

    /// <summary>
    /// The least y of the normal of a surface whose own slope the cover test follows. 0.5 is a slope of 60 degrees.
    /// </summary>
    public float OwnSlopeLeastUp { get; set; } = 0.5f;
}
