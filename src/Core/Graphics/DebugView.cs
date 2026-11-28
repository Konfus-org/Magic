namespace Magic.Graphics;

/// <summary>
/// Where a debug view lands in the frame.
/// </summary>
public enum DebugViewStage
{
    /// <summary>
    /// The view writes light into the picture before the post effects, so the exposure and the tonemap finish it as
    /// they do the picture, and an HDR screenshot saves its light.
    /// </summary>
    Light,

    /// <summary>
    /// The view writes values to show as they are, after the post effects, with no exposure or tonemap.
    /// </summary>
    Data,
}

/// <summary>
/// A view of one part of the frame in place of the finished picture, which the gem that owns its data registers with
/// <see cref="DebugViews"/> and draws while it shows.
/// </summary>
/// <remarks>
/// The console and the tools name it by its <see cref="Key"/>, as <c>ShadowMaps.Cascades</c>. A step compares
/// <see cref="RenderFrame.DebugView"/> with its own views to know which one to draw.
/// </remarks>
/// <param name="Owner">The gem that draws it, as the project lists it.</param>
/// <param name="Name">Its name in its gem, unique there.</param>
/// <param name="Stage">Where it lands in the frame.</param>
/// <param name="Summary">What it shows, in one sentence, for <c>query DebugViews</c> and the debug UI.</param>
public readonly record struct DebugView(string Owner, string Name, DebugViewStage Stage, string Summary)
{
    /// <summary>
    /// The gem and the name, as <c>Owner.Name</c>, made once, so a frame formats no text.
    /// </summary>
    public string Key { get; } = $"{Owner}.{Name}";
}
