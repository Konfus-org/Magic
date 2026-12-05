using System.ComponentModel;
using Magic.Configuration;

namespace Magic.SkyOcclusion;

/// <summary>
/// The map of the heights from above, and how the sky's light fades under what covers a point. The talk that the gem
/// comes from gives no numbers, so these are Magic's.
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

    /// <summary>
    /// The metres over the camera at which the view from above starts. What is higher is drawn at that height.
    /// </summary>
    public float Above { get; set; } = 100;

    /// <summary>
    /// The metres from the top of the view to its bottom.
    /// </summary>
    public float Depth { get; set; } = 400;

    /// <summary>
    /// The metres along the world x and z of a point's normal at which the height over it is read, as the talk offsets
    /// the sample by the normal's XY. A wall that faces out reads the open ground beside it. It stays well under the
    /// size of a room: at 1 m, the walls of a room of 2 m read past its roof and saw the sky.
    /// </summary>
    public float NormalOffset { get; set; } = 1;

    /// <summary>
    /// The metres under the height of what covers a point over which its sky goes from seen to hidden. A roof covers
    /// the room under it whole, so the fade is short: the blur of the heights softens the edge of what covers.
    /// </summary>
    public float Falloff { get; set; } = 0.25f;

    /// <summary>
    /// The metres under the top of what covers a point, before the blur, within which the point still counts as that
    /// top. A point deeper under it than twice this, such as a ceiling or a wall under a roof thinner than the falloff,
    /// sees no sky. Keep it under the thickness of the thinnest roof and over the error of a top surface in the map.
    /// </summary>
    public float UnderBias { get; set; } = 0.06f;

    /// <summary>
    /// The metres that the camera moves from where the map was last drawn before the map is drawn again. The talk
    /// draws the map once, offline; between redraws the map keeps what it drew, and its centre stays where it was.
    /// </summary>
    public float RedrawDistance { get; set; } = 16;

    /// <summary>
    /// Gives a solid point the part of the sky that it sees, from the horizons of the heights around it, and takes
    /// what covers it as a thin sheet, so the ground under an eave sees the sky past the eave's edge. Off, a point
    /// under a cover sees no sky, as the talk's fade and the cover test give it.
    /// </summary>
    public bool IsHorizonOn { get; set; } = true;

    /// <summary>
    /// The metres from a point to the last step of the march to its horizons. What is farther hides no sky, and a
    /// cover that does not end within it hides the sky whole.
    /// </summary>
    public float HorizonReach { get; set; } = 16;

    /// <summary>
    /// The steps of the march along each of its 8 directions. The distance of a step grows with the square of its
    /// index, so the first steps are the nearest together. Each step is one read of the heights, for each texel
    /// when the map is drawn and for each pixel under a cover.
    /// </summary>
    public int HorizonSteps { get; set; } = 12;
}
