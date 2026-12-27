using System.Buffers;
using Magic.Debugging;
using Magic.Media;
using Magic.SdlBindings;
using Magic.Utils;
using static Magic.SdlBindings.SDL_PixelFormat;
using static Magic.SdlBindings.SDL3;

namespace Magic.SdlPlatform;

/// <summary>
/// SDL for the gem's run, with its window.
/// </summary>
/// <remarks>
/// <see cref="Platform"/> pumps SDL's events. Headless, it starts only SDL's gamepads and opens no window. SDL's windows
/// and events belong to the process's first thread, the platform thread, which makes the gem.
/// </remarks>
internal sealed unsafe class SdlWindow : Disposable
{
    /// <summary>
    /// The window; null when headless.
    /// </summary>
    public readonly SDL_Window* Pointer;

    /// <summary>
    /// What holds the window's Metal layer on macOS, so its handle has one to name; null elsewhere.
    /// </summary>
    public readonly void* MetalView;

    private readonly WindowHandoff _handoff;

    public SdlWindow(WindowHandoff handoff, WindowSettings settings, string title, Log log)
    {
        _handoff = handoff;
        uint systems = handoff.HasWindow ? SDL_INIT_VIDEO | SDL_INIT_GAMEPAD : SDL_INIT_GAMEPAD;
        if (!SDL_Init(systems))
            throw new InvalidOperationException($"SDL did not start: {Sdl.Error}");

        // Tracked in creation order, so on disposal the Metal view goes first, then the window, then SDL.
        Track(SDL_Quit);
        if (!handoff.HasWindow)
            return;

        ulong mode = settings.Mode switch
        {
            WindowMode.Fullscreen => SDL_WINDOW_FULLSCREEN,
            WindowMode.Maximized => SDL_WINDOW_MAXIMIZED,
            WindowMode.Windowed => 0,
            _ => throw new ArgumentOutOfRangeException(
                nameof(settings),
                settings.Mode,
                "There is no such window mode."
            ),
        };

        // macOS draws through a Metal layer, which the window must be opened for; elsewhere the OS's window is enough.
        // The window opens centered on its display, as one already fullscreen or maximized can't be moved there.
        ulong flags =
            mode
            | (settings.IsResizable ? SDL_WINDOW_RESIZABLE : 0)
            | SDL_WINDOW_HIGH_PIXEL_DENSITY
            | (OperatingSystem.IsMacOS() ? SDL_WINDOW_METAL : 0);
        long centered = SDL_WINDOWPOS_CENTERED_MASK | FindDisplay(settings.Display, log);
        uint properties = SDL_CreateProperties();
        SetNumber(properties, SDL_PROP_WINDOW_CREATE_FLAGS_NUMBER, (long)flags);
        SetNumber(properties, SDL_PROP_WINDOW_CREATE_X_NUMBER, centered);
        SetNumber(properties, SDL_PROP_WINDOW_CREATE_Y_NUMBER, centered);
        SetNumber(properties, SDL_PROP_WINDOW_CREATE_WIDTH_NUMBER, settings.WindowedSize.Width);
        SetNumber(properties, SDL_PROP_WINDOW_CREATE_HEIGHT_NUMBER, settings.WindowedSize.Height);
        fixed (
            byte* name = SDL_PROP_WINDOW_CREATE_TITLE_STRING,
                text = CString.ToBytes(title)
        )
        {
            SDL_SetStringProperty(properties, name, text);
        }

        Pointer = SDL_CreateWindowWithProperties(properties);
        SDL_DestroyProperties(properties);

        if (Pointer == null)
        {
            string error = Sdl.Error;
            SDL_Quit();

            throw new InvalidOperationException($"SDL did not open a window: {error}");
        }

        Track(() => SDL_DestroyWindow(Pointer));
        if (OperatingSystem.IsMacOS())
        {
            MetalView = SDL_Metal_CreateView(Pointer);
            Track(() => SDL_Metal_DestroyView(MetalView));
        }

        ReadSize();
        handoff.IsFocused = (SDL_GetWindowFlags(Pointer) & SDL_WINDOW_INPUT_FOCUS) != 0;

        // Typed characters come as text events only while text input is on: always, as a desktop has no on-screen
        // keyboard for it to bring up.
        if (!SDL_StartTextInput(Pointer))
            log.Warn($"Typed text is not read: {Sdl.Error}");

        handoff.Clipboard = ReadClipboard();
    }

    /// <summary>
    /// The clipboard's text, which SDL hands out as a copy that is freed once read.
    /// </summary>
    public static string ReadClipboard()
    {
        byte* text = SDL_GetClipboardText();
        string value = CString.Read(text);
        SDL_free(text);

        return value;
    }

    /// <summary>
    /// Finds SDL's id of the display at <paramref name="index"/> in its list; the main display, with a warning, when
    /// there is no such display.
    /// </summary>
    public static uint FindDisplay(int index, Log log)
    {
        int count;
        uint* displays = SDL_GetDisplays(&count);
        uint display = index >= 0 && index < count ? displays[index] : SDL_GetPrimaryDisplay();
        SDL_free(displays);
        if (index < 0 || index >= count)
            log.Warn($"There is no display {index}: there are {count}, from 0. The window shows on the main one.");

        return display;
    }

    /// <summary>
    /// Reads the window's size in pixels and its display's scale, and writes them whole to the hand-off for any thread.
    /// </summary>
    /// <remarks>
    /// Call it only on the platform thread.
    /// </remarks>
    public void ReadSize()
    {
        int width = 0;
        int height = 0;
        SDL_GetWindowSizeInPixels(Pointer, &width, &height);
        Volatile.Write(ref _handoff.Width, width);
        Volatile.Write(ref _handoff.Height, height);
        Volatile.Write(ref _handoff.DisplayScale, SDL_GetWindowDisplayScale(Pointer));
    }

    /// <summary>
    /// Shows <paramref name="image"/>, which is uncompressed, as the window's icon.
    /// </summary>
    /// <remarks>
    /// Call it only on the platform thread.
    /// </remarks>
    public void ShowIcon(Texture image, Log log)
    {
        TextureLevel top = image.Levels[0];
        using MemoryHandle pixels = image.Pixels.Pin();
        SDL_Surface* surface = SDL_CreateSurfaceFrom(
            top.Width,
            top.Height,
            SDL_PIXELFORMAT_RGBA32,
            pixels.Pointer,
            top.Width * 4
        );
        if (surface == null || !SDL_SetWindowIcon(Pointer, surface))
            log.Warn($"The window's icon was not shown: {Sdl.Error}");

        SDL_DestroySurface(surface);
    }

    // Sets the named number in properties.
    private static void SetNumber(uint properties, ReadOnlySpan<byte> name, long value)
    {
        fixed (byte* key = name)
        {
            SDL_SetNumberProperty(properties, key, value);
        }
    }
}
