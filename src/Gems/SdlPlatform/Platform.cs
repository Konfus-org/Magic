using System.Diagnostics.Metrics;
using Magic.Debugging;
using Magic.Files;
using Magic.Platform;
using Magic.SdlBindings;
using Magic.Utils;
using static Magic.SdlBindings.SDL_EventType;
using static Magic.SdlBindings.SDL3;

namespace Magic.SdlPlatform;

/// <summary>
/// The platform thread's side of SDL: it pumps events to the game thread, and gives the window and clipboard their
/// changes.
/// </summary>
/// <remarks>
/// It also measures the RAM that the process holds.
/// </remarks>
internal sealed class Platform : Disposable, IOsEvents, IOsShell
{
    // The longest a pump waits for the OS's next event, so what was handed to the platform thread is never kept
    // longer.
    private const int PumpWaitMs = 10;

    private readonly SdlWindow _sdl;

    private readonly WindowHandoff _handoff;

    private readonly Meter _meter;

    private readonly Log _log;

    internal Platform(SdlWindow sdl, WindowHandoff handoff, IFileSystem files, Metrics metrics, Log log)
    {
        _sdl = sdl;
        _handoff = handoff;
        _log = log;

        // The gem's meter goes with it, so nothing holds the gem's code once it unloads. The OS is asked only when the
        // meter is read, as the number is the process's rather than a frame's.
        _meter = metrics.CreateMeter("Magic.Gems.SdlPlatform");
        Track(_meter);
        _meter.CreateObservableGauge<long>(
            "magic.gems.sdl_platform.process.memory.usage",
            () => ProcessMemory.GetPrivateResidentBytes(files) is { } bytes ? [new(bytes)] : [],
            "By",
            "RAM only this process holds, as the OS's tools show it."
        );
    }

    /// <summary>
    /// Gives the window and clipboard what the game thread set, then hands the game thread the SDL events since the
    /// last pump.
    /// </summary>
    /// <remarks>
    /// When there are no events, it waits up to <see cref="PumpWaitMs"/> for one. Call it only on the platform thread.
    /// </remarks>
    public unsafe void Pump()
    {
        if (_sdl.Pointer != null)
        {
            if (Interlocked.Exchange(ref _handoff.TitleToShow, null) is { } title)
            {
                fixed (byte* text = CString.ToBytes(title))
                {
                    SDL_SetWindowTitle(_sdl.Pointer, text);
                }
            }

            if (Interlocked.Exchange(ref _handoff.IconToShow, null) is { } icon)
                _sdl.ShowIcon(icon, _log);

            if (Interlocked.Exchange(ref _handoff.ClipboardToSet, null) is { } clipboard)
            {
                fixed (byte* text = CString.ToBytes(clipboard))
                {
                    SDL_SetClipboardText(text);
                }
            }

            Volatile.Write(ref _handoff.PixelDensity, SDL_GetWindowPixelDensity(_sdl.Pointer));
            _sdl.ReadSize();
        }

        SDL_Event sdlEvent;
        if (!SDL_WaitEventTimeout(&sdlEvent, PumpWaitMs))
            return;

        do
        {
            SDL_EventType type = (SDL_EventType)sdlEvent.type;
            string text = string.Empty;
            if (type == SDL_EVENT_KEYBOARD_ADDED)
                text = CString.Read(SDL_GetKeyboardNameForID(sdlEvent.kdevice.which));
            else if (type == SDL_EVENT_MOUSE_ADDED)
                text = CString.Read(SDL_GetMouseNameForID(sdlEvent.mdevice.which));
            else if (type == SDL_EVENT_TEXT_INPUT)
                text = CString.Read(sdlEvent.text.text);
            else if (type == SDL_EVENT_CLIPBOARD_UPDATE)
                Volatile.Write(ref _handoff.Clipboard, SdlWindow.ReadClipboard());

            _handoff.Events.Writer.TryWrite((sdlEvent, text));
        } while (SDL_PollEvent(&sdlEvent));
    }

    public void RevealFile(string file) => FileManager.Reveal(file, IFileSystem.GetParent(file), _log);
}
