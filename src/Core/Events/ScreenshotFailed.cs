namespace Magic.Events;

/// <summary>
/// Says that the renderer could not write the screenshot that a <see cref="ScreenshotRequested"/> asked for at
/// <paramref name="Path"/>, and why.
/// </summary>
/// <remarks>
/// The causes are a run with no GPU provider, and a picture that could not be read back or written. A frame that has
/// no picture of the window gives no failure: the renderer tries again in each later frame. So a part that waits
/// for the file of a renderer that draws nothing waits until its own limit or the end of the run.
/// </remarks>
public record struct ScreenshotFailed(string Path, string Error) : IEvent
{
    public bool IsHandled { get; set; }
}
