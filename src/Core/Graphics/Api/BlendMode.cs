namespace Magic.Graphics.Api;

/// <summary>
/// How a draw's colour lands on what the target holds.
/// </summary>
public enum BlendMode : byte
{
    /// <summary>
    /// Replaces it.
    /// </summary>
    Opaque,

    /// <summary>
    /// Blends over it by the colour's alpha, the colour premultiplied.
    /// </summary>
    Alpha,
}
