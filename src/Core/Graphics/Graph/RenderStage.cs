namespace Magic.Graphics.Graph;

/// <summary>
/// Where a pass runs in the frame: passes of a lower <see cref="Order"/> run first.
/// </summary>
/// <remarks>
/// Stages set the order in which the passes of a view count as recorded, whichever gem records them. A pass then runs
/// as early as the uses that it declares let it, so a pass of a later stage can run before one of an earlier stage
/// that it does not depend on. Core names the stages of its own passes. A gem names the stages of its phases, with an
/// order between Core's, and a gem that records in the phase of another gem uses that gem's stage.
/// </remarks>
public readonly record struct RenderStage(byte Order)
{
    /// <summary>
    /// The first stage: uploads, clears, and the work on them that must come before any draw.
    /// </summary>
    public static readonly RenderStage Prepare = new(0);

    /// <summary>
    /// The output: each view's picture into its render texture or its section of the window.
    /// </summary>
    public static readonly RenderStage Output = new(200);

    /// <summary>
    /// After the views are on the window: the screenshots and the cover of a load.
    /// </summary>
    public static readonly RenderStage Cover = new(250);

    /// <summary>
    /// The last stage: draws over the finished picture, as a debug UI does.
    /// </summary>
    public static readonly RenderStage Overlay = new(byte.MaxValue);
}
