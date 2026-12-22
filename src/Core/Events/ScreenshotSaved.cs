namespace Magic.Events;

/// <summary>
/// Says that the renderer wrote the screenshot that a <see cref="ScreenshotRequested"/> asked for, to
/// <paramref name="Path"/>.
/// </summary>
public record struct ScreenshotSaved(string Path) : IEvent
{
    public bool IsHandled { get; set; }
}
