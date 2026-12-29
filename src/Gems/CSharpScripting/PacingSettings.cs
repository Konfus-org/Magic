namespace Magic.CSharpScripting;

/// <summary>
/// How much less often a behavior far from each camera updates.
/// </summary>
public sealed class PacingSettings
{
    /// <summary>
    /// The distance from the nearest camera within which a behavior updates each frame.
    /// </summary>
    /// <remarks>
    /// At n times this distance, it updates each n frames.
    /// </remarks>
    public float FullRateMetres
    {
        get;
        set => field = MathF.Max(value, 1);
    } = 64;

    /// <summary>
    /// The most frames between two updates of a behavior, however far it is.
    /// </summary>
    public int MaxIntervalFrames
    {
        get;
        set => field = Math.Max(value, 1);
    } = 32;
}
