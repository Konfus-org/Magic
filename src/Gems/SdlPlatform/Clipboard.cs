using Magic.Platform;
using Magic.Threading;

namespace Magic.SdlPlatform;

/// <summary>
/// Reads and sets the window's clipboard text through SDL3.
/// </summary>
/// <remarks>
/// Headless, it keeps its text to itself. The platform thread gives the OS what the game thread sets.
/// </remarks>
internal sealed class Clipboard(WindowHandoff handoff, Threads threads) : IClipboard
{
    /// <summary>
    /// What the window's clipboard holds, as its last event said; headless, only what was set here.
    /// </summary>
    public string Text
    {
        get => Volatile.Read(ref handoff.Clipboard);
        set
        {
            WindowHandoff.ThrowIfNotOnGame(threads);
            Volatile.Write(ref handoff.Clipboard, value);
            if (handoff.HasWindow)
                Volatile.Write(ref handoff.ClipboardToSet, value);
        }
    }
}
