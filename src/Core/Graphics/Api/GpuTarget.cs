namespace Magic.Graphics.Api;

/// <summary>
/// Whether a draw pass keeps, clears or ignores what a target holds as it begins.
/// </summary>
public enum TargetLoad : byte
{
    Keep,
    Clear,

    /// <summary>
    /// Whatever it holds, which is fastest when every pixel is drawn.
    /// </summary>
    Discard,
}

/// <summary>
/// One colour or depth target of a draw pass: level 0 of a texture, and what to do with what it holds.
/// </summary>
/// <remarks>
/// A clear writes zero: black for colour, infinitely far for depth, as depth is reversed.
/// </remarks>
public readonly record struct GpuTarget
{
    public GpuTarget() { }

    public required GpuTexture Texture { get; init; }

    public TargetLoad Load { get; init; } = TargetLoad.Keep;
}
