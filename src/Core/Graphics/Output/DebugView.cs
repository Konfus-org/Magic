namespace Magic.Graphics.Output;

/// <summary>
/// A view of one part of the frame in place of the finished picture, which the gem that owns its data registers with
/// <see cref="DebugViews"/> and draws while it shows.
/// </summary>
/// <param name="Summary">What it shows, in one sentence, for <c>query DebugViews</c> and the debug UI.</param>
public record DebugView(string Summary)
{
    /// <summary>
    /// The typed identity used to select this view. It is unique for this instance.
    /// </summary>
    public Guid Id { get; } = Guid.NewGuid();
}
