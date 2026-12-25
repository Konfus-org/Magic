using Magic.Platform;
using Magic.Threading;

namespace Magic.SdlPlatform;

/// <summary>
/// Reads and sets the window's clipboard text through SDL3.
/// </summary>
/// <remarks>
/// Headless, it keeps its text to itself. The platform thread gives the OS what the game thread sets.
/// </remarks>
internal sealed class Clipboard(SdlWindow sdl, Threads threads) : IClipboard
{
    /// <summary>
    /// What the window's clipboard holds, as its last event said; headless, only what was set here.
    /// </summary>
    public unsafe string Text
    {
        get => Volatile.Read(ref sdl.Clipboard);
        set
        {
            SdlWindow.ThrowIfNotOnGame(threads);
            Volatile.Write(ref sdl.Clipboard, value);
            if (sdl.Pointer != null)
                Volatile.Write(ref sdl.ClipboardToSet, value);
        }
    }
}
