namespace Magic.Graphics.Api;

/// <summary>
/// How a draw's color lands on what the target holds.
/// </summary>
public enum BlendMode : byte
{
    /// <summary>
    /// Replaces it.
    /// </summary>
    Opaque,

    /// <summary>
    /// Blends over it by the color's alpha, the color premultiplied.
    /// </summary>
    Alpha,
}
