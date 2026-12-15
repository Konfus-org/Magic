namespace Magic.Graphics.Output;

/// <summary>
/// What the output pass shows, as <c>Core/Output.slang</c>'s <c>OutputMode</c>.
/// </summary>
public enum OutputMode : uint
{
    /// <summary>
    /// A picture for the display, linear: the target encodes it.
    /// </summary>
    Display,

    /// <summary>
    /// A picture in HDR with no post effects: clamped.
    /// </summary>
    Clamped,

    /// <summary>
    /// A depth, white near and black at the far distance.
    /// </summary>
    Depth,

    /// <summary>
    /// A motion in UV units.
    /// </summary>
    Motion,

    /// <summary>
    /// A value that is not a colour, such as a normal: stored as it is in the sRGB target.
    /// </summary>
    RawValue,
}
