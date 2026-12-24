namespace Magic.Events;

/// <summary>
/// Asks the renderer to save the frame that it drew as a PNG file at <paramref name="Path"/>, or, for a path that ends
/// in <c>.pfm</c>, the frame's lit light before the exposure as a PFM of linear floats.
/// </summary>
/// <remarks>
/// The path is in the <c>Screenshots/</c> folder beside Magic. When the file exists, the renderer publishes a
/// <see cref="ScreenshotSaved"/>. When it cannot write the file, it publishes a <see cref="ScreenshotFailed"/>.
/// While the renderer draws no picture of the window, it publishes neither and tries again in each later frame, so a
/// part that waits needs its own limit.
/// </remarks>
public record struct ScreenshotRequested(string Path) : IEvent
{
    public bool IsHandled { get; set; }
}
