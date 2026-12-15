namespace Magic.Graphics.Api;

/// <summary>
/// How a draw's depth is tested and written.
/// </summary>
/// <remarks>
/// Depth is reversed: 1 at the near plane and 0 at infinity, so a nearer value is greater.
/// </remarks>
public enum DepthMode : byte
{
    /// <summary>
    /// No depth target, or one left alone.
    /// </summary>
    None,

    /// <summary>
    /// Nearer or as near passes, and the depth is written.
    /// </summary>
    TestAndWrite,

    /// <summary>
    /// Every fragment passes and writes its depth over what the target holds, as a copy or a clear of a rectangle does.
    /// </summary>
    Always,

    /// <summary>
    /// Nearer or as near passes, and the depth is not written, as for what blends over the depth of a prepass.
    /// </summary>
    Test,
}
