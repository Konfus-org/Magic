namespace Magic.Events;

/// <summary>
/// Says that the renderer could not write the screenshot that a <see cref="ScreenshotRequested"/> asked for at
/// <paramref name="Path"/>, and why.
/// </summary>
/// <remarks>
/// Each request ends with this event or with a <see cref="ScreenshotSaved"/>, so a part that waits for the file can
/// stop its wait.
/// </remarks>
public record struct ScreenshotFailed(string Path, string Error) : IEvent
{
    public bool IsHandled { get; set; }
}
