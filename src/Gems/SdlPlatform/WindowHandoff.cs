using System.Threading.Channels;
using Magic.Media;
using Magic.SdlBindings;
using Magic.Threading;

namespace Magic.SdlPlatform;

/// <summary>
/// What the platform and game threads hand each other: SDL's events, and the state of the window and the clipboard.
/// </summary>
/// <remarks>
/// <see cref="SdlWindow"/> and <see cref="Platform"/> write what SDL says, on the platform thread. <see cref="Window"/>,
/// <see cref="Clipboard"/> and <see cref="Input"/> read it, and write what the game sets. It is data alone: it makes no
/// call of SDL.
/// </remarks>
internal sealed class WindowHandoff(bool hasWindow)
{
    /// <summary>
    /// SDL's events, pumped on the platform thread and applied on the game thread, each with the text SDL holds only
    /// until the platform thread's next pump: the name of the keyboard or mouse it adds, or what was typed.
    /// </summary>
    public readonly Channel<(SDL_Event Event, string Text)> Events = Channel.CreateUnbounded<(SDL_Event, string)>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = true }
    );

    /// <summary>
    /// What the game thread set on the window and clipboard, each written whole and taken by the platform thread's next
    /// pump; null once taken.
    /// </summary>
    public string? TitleToShow;

    /// <summary>
    /// The image of the window's icon, uncompressed; null once taken.
    /// </summary>
    public Texture? IconToShow;

    public string? ClipboardToSet;

    /// <summary>
    /// What the window's clipboard holds, as its last event said; headless, only what was set on it.
    /// </summary>
    public string Clipboard = string.Empty;

    /// <summary>
    /// Window pixels to SDL's points, written whole by each pump for the game thread's mouse motion.
    /// </summary>
    public float PixelDensity = 1;

    /// <summary>
    /// The window's size in pixels and its display's scale, read by the platform thread as the window opens and on each
    /// pump, and written whole for any thread; 0 and 1 when headless.
    /// </summary>
    public int Width;

    public int Height;

    public float DisplayScale = 1;

    /// <summary>
    /// Whether the window has the keyboard's focus, as its last focus event said; always true when headless.
    /// </summary>
    /// <remarks>
    /// Use it only on the game thread.
    /// </remarks>
    public bool IsFocused = true;

    /// <summary>
    /// Whether the run has a window; false when headless.
    /// </summary>
    public bool HasWindow { get; } = hasWindow;

    /// <summary>
    /// Throws if the caller is not on the game thread, because SDL's window and clipboard belong to it.
    /// </summary>
    /// <remarks>
    /// On some systems, a call from a worker works, and on others it crashes.
    /// </remarks>
    public static void ThrowIfNotOnGame(Threads threads)
    {
        if (!threads.IsCurrent(EngineThread.Game))
            throw new InvalidOperationException("The window and clipboard are the game thread's.");
    }
}
