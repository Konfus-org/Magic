namespace Magic.Graphics;

/// <summary>
/// A view of one part of the frame in place of the finished picture, which the gem that owns its data registers with
/// <see cref="DebugViews"/> and draws while it shows.
/// </summary>
/// <remarks>
/// The console and the tools name it by its <see cref="Key"/>, as <c>Output.Depth</c>. A step compares
/// <see cref="RenderFrame.DebugView"/> with the views that it registered to know which one to draw.
/// </remarks>
/// <param name="Owner">The gem that draws it, as the project lists it.</param>
/// <param name="Name">Its name in its gem, unique there.</param>
/// <param name="Summary">What it shows, in one sentence, for <c>query DebugViews</c> and the debug UI.</param>
public sealed record DebugView(string Owner, string Name, string Summary)
{
    /// <summary>
    /// How a renderer's shading draws the view in place of the light, or null for a view that its gem draws itself.
    /// A gem that writes an image of <see cref="SurfaceImages"/> sets it to show its image.
    /// </summary>
    public SurfaceDebugView? Surface { get; init; }

    /// <summary>
    /// The gem and the name, as <c>Owner.Name</c>, made once, so a frame formats no text.
    /// </summary>
    public string Key { get; } = $"{Owner}.{Name}";
}
