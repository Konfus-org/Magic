using System.Drawing;
using Magic.Projects;

namespace Magic.SdlPlatform;

/// <summary>
/// The window's settings, with the frames' pace and the pause while the window has no focus.
/// </summary>
public sealed class SdlPlatformSettings
{
    /// <summary>
    /// How the window shows: fullscreen fills the display without a border, maximized fills it as a window, and
    /// windowed is a window of its last size.
    /// </summary>
#if DEBUG
    public WindowMode Mode { get; set; } = WindowMode.Maximized;
#else
    public WindowMode Mode { get; set; } = WindowMode.Fullscreen;
#endif

    /// <summary>
    /// The window's size in pixels when it is windowed, until it is resized.
    /// </summary>
    [Restart]
    public Size WindowedSize { get; set; } = new(1280, 720);

    /// <summary>
    /// Whether the window's edges can be dragged to resize it when it is windowed.
    /// </summary>
    public bool IsResizable { get; set; } = true;

    /// <summary>
    /// The display the window shows on, by its place in the system's list of displays; the first is usually the main
    /// one.
    /// </summary>
    public int Display { get; set; }

    /// <summary>
    /// The most frames a second while the window has the focus; 0 for no cap.
    /// </summary>
    /// <remarks>
    /// Vsync caps them at the display's rate too.
    /// </remarks>
    public int MaxFrameRate { get; set; }

    /// <summary>
    /// The most frames a second while the window doesn't have the focus, to spare the machine; 0 for no cap.
    /// </summary>
    public int UnfocusedMaxFrameRate { get; set; }

    /// <summary>
    /// Whether the world pauses while the window doesn't have the focus, and goes on as it gets it back.
    /// </summary>
    /// <remarks>
    /// A world that was paused before stays paused.
    /// </remarks>
    public bool IsPausedWhenUnfocused { get; set; }
}

/// <summary>
/// How the window shows.
/// </summary>
public enum WindowMode
{
    Fullscreen,
    Maximized,
    Windowed,
}
