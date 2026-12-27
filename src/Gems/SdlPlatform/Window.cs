using System.Buffers;
using Magic.Debugging;
using Magic.Media;
using Magic.Platform;
using Magic.SdlBindings;
using Magic.Threading;
using Magic.Utils;
using static Magic.SdlBindings.SDL_PixelFormat;
using static Magic.SdlBindings.SDL3;

namespace Magic.SdlPlatform;

/// <summary>
/// The window through SDL3; there is none when headless.
/// </summary>
/// <remarks>
/// <para>
/// The platform thread shows what the game thread sets on it.
/// </para>
/// <para>
/// It also paces the frames: <see cref="Update"/> waits out the frame cap of its settings. One cap applies while the
/// window has the focus, and another while it does not.
/// </para>
/// </remarks>
internal sealed class Window : IWindow
{
    // Null when headless.
    private readonly SdlWindow? _sdl;

    private readonly WindowHandoff _handoff;

    private readonly WindowSettings _settings;

    private readonly App _app;

    private readonly Threads _threads;

    private readonly Assets _assets;

    private readonly TimeProvider _time;

    private readonly Action<TimeSpan> _wait;

    private readonly Log _log;

    // The window is made with the app's name, which it shows until another title is set.
    private string _title;

    // What the window was last given, to show a change of the settings.
    private Placement _shown;

    // When the last frame the frame cap held back was let go, 0 before the first.
    private long _pacedTimestamp;

    /// <summary>
    /// Shows <paramref name="sdl"/>, which is null when headless.
    /// </summary>
    /// <remarks>
    /// <paramref name="wait"/> holds the game thread back for a time, for the frame cap.
    /// </remarks>
    internal Window(
        SdlWindow? sdl,
        WindowHandoff handoff,
        WindowSettings settings,
        App app,
        Threads threads,
        Assets assets,
        TimeProvider time,
        Action<TimeSpan> wait,
        Log log
    )
    {
        _sdl = sdl;
        _handoff = handoff;
        _settings = settings;
        _app = app;
        _title = app.Name;
        _threads = threads;
        _assets = assets;
        _time = time;
        _wait = wait;
        _log = log;
        _shown = new Placement(settings.Mode, settings.Display, settings.IsResizable);
        if (sdl is null)
            return;

        Handle = ReadHandle(sdl);
        Icon = assets.GetDefault<Icon>();
    }

    public string Title
    {
        get => _title;
        set
        {
            WindowHandoff.ThrowIfNotOnGame(_threads);
            _title = value;
            Volatile.Write(ref _handoff.TitleToShow, value);
        }
    }

    /// <summary>
    /// The icon that the window shows.
    /// </summary>
    /// <remarks>
    /// Set it only on the game thread. It reaches the window after it and its image load, unless another icon was set
    /// meanwhile.
    /// </remarks>
    public AssetHandle<Icon> Icon
    {
        get;
        set
        {
            WindowHandoff.ThrowIfNotOnGame(_threads);
            field = value;
            if (_sdl is { } sdl)
                ShowIconAsync(sdl, value).FireAndForget(_log);
        }
    }

    /// <summary>
    /// 0 when headless.
    /// </summary>
    public int Width => Volatile.Read(ref _handoff.Width);

    /// <summary>
    /// 0 when headless.
    /// </summary>
    public int Height => Volatile.Read(ref _handoff.Height);

    /// <summary>
    /// 1 when headless.
    /// </summary>
    public float DisplayScale => Volatile.Read(ref _handoff.DisplayScale);

    public WindowHandle Handle { get; }

    /// <summary>
    /// Shows a changed window mode, display or resizability on the platform thread, then waits out the frame cap.
    /// </summary>
    /// <remarks>
    /// Call it only on the game thread.
    /// </remarks>
    internal void Update()
    {
        Placement settings = new(_settings.Mode, _settings.Display, _settings.IsResizable);
        if (settings != _shown && _sdl is { } sdl)
            ShowWindowAsync(sdl, _shown, settings).FireAndForget(_log);

        _shown = settings;

        // The frame is held back until a frame at the cap's rate is due after the last one held back, so frames start
        // no faster than the cap; a frame already late is let go at once, and the next is due a whole frame after it.
        int framesPerSecond = _handoff.IsFocused ? _settings.MaxFrameRate : _settings.UnfocusedMaxFrameRate;
        if (framesPerSecond <= 0)
            return;

        long now = _time.GetTimestamp();
        long due = _pacedTimestamp + (_time.TimestampFrequency / framesPerSecond);
        if (due > now)
            _wait(_time.GetElapsedTime(now, due));

        _pacedTimestamp = Math.Max(due, now);
    }

    // Gets the named pointer in a window's properties; 0 when there is none.
    private static unsafe nint GetPointer(uint properties, ReadOnlySpan<byte> name)
    {
        fixed (byte* key = name)
        {
            return (nint)SDL_GetPointerProperty(properties, key, null);
        }
    }

    // Maximized and windowed leave fullscreen first, because a fullscreen window neither maximizes nor restores.
    // Windowed returns the window to its last size.
    private static unsafe void SetMode(SdlWindow sdl, WindowMode mode)
    {
        SDL_SetWindowFullscreen(sdl.Pointer, mode == WindowMode.Fullscreen);
        if (mode == WindowMode.Maximized)
            SDL_MaximizeWindow(sdl.Pointer);
        else if (mode == WindowMode.Windowed)
            SDL_RestoreWindow(sdl.Pointer);
    }

    // Reads what the OS knows the window by, from SDL's properties.
    private static unsafe WindowHandle ReadHandle(SdlWindow sdl)
    {
        if (OperatingSystem.IsMacOS())
            return new WindowHandle(WindowSystem.Cocoa, 0, (nint)SDL_Metal_GetLayer(sdl.MetalView));

        uint properties = SDL_GetWindowProperties(sdl.Pointer);
        if (OperatingSystem.IsWindows())
        {
            return new WindowHandle(
                WindowSystem.Windows,
                GetPointer(properties, SDL_PROP_WINDOW_WIN32_INSTANCE_POINTER),
                GetPointer(properties, SDL_PROP_WINDOW_WIN32_HWND_POINTER)
            );
        }

        // Linux runs on either, whichever SDL found.
        nint wayland = GetPointer(properties, SDL_PROP_WINDOW_WAYLAND_DISPLAY_POINTER);
        if (wayland != 0)
        {
            return new WindowHandle(
                WindowSystem.Wayland,
                wayland,
                GetPointer(properties, SDL_PROP_WINDOW_WAYLAND_SURFACE_POINTER)
            );
        }

        fixed (byte* window = SDL_PROP_WINDOW_X11_WINDOW_NUMBER)
        {
            return new WindowHandle(
                WindowSystem.X11,
                GetPointer(properties, SDL_PROP_WINDOW_X11_DISPLAY_POINTER),
                (nint)SDL_GetNumberProperty(properties, window, 0)
            );
        }
    }

    // It does nothing if the run ended or another icon was set meanwhile. If the icon does not load or is compressed,
    // it logs a warning, and the window keeps its icon.
    private async Task ShowIconAsync(SdlWindow sdl, AssetHandle<Icon> icon)
    {
        if (icon == AssetHandle<Icon>.None)
            return;

        CancellationToken lifetime = _app.Lifetime;
        Result<Icon> loaded = await _assets.LoadAsync(icon, null, lifetime).ConfigureAwait(false);
        Result<Texture> image = loaded.Ok
            ? await _assets.LoadAsync(loaded.Value.Image, null, lifetime).ConfigureAwait(false)
            : Result.Failure(loaded.Error);
        if (!image.Ok)
        {
            _log.Warn($"The window's icon was not shown: {image.Error}");

            return;
        }

        await _threads.Enter(EngineThread.Platform);
        if (lifetime.IsCancellationRequested || Icon != icon)
            return;

        Texture texture = image.Value;
        if (texture.Format is not (TextureFormat.Rgba8Srgb or TextureFormat.Rgba8Unorm))
        {
            _log.Warn($"The window's icon was not shown: its image is {texture.Format}, not uncompressed.");

            return;
        }

        TextureLevel top = texture.Levels[0];
        using MemoryHandle pixels = texture.Pixels.Pin();
        unsafe
        {
            SDL_Surface* surface = SDL_CreateSurfaceFrom(
                top.Width,
                top.Height,
                SDL_PIXELFORMAT_RGBA32,
                pixels.Pointer,
                top.Width * 4
            );
            if (surface == null || !SDL_SetWindowIcon(sdl.Pointer, surface))
                _log.Warn($"The window's icon was not shown: {Sdl.Error}");

            SDL_DestroySurface(surface);
        }
    }

    // Gives the window the display, mode and resizability settings change from
    // old, on the platform thread, unless the run ended meanwhile.
    private async Task ShowWindowAsync(SdlWindow sdl, Placement old, Placement settings)
    {
        CancellationToken lifetime = _app.Lifetime;
        await _threads.Enter(EngineThread.Platform);
        if (lifetime.IsCancellationRequested)
            return;

        // It moves to another display as a window, as one fullscreen or maximized can't be moved: once it is a window,
        // which some systems finish later, centered there, then back in its mode.
        bool isMoving = settings.Display != old.Display;
        unsafe
        {
            if (isMoving)
            {
                SetMode(sdl, WindowMode.Windowed);
                SDL_SyncWindow(sdl.Pointer);
                int centered = (int)(SDL_WINDOWPOS_CENTERED_MASK | SdlWindow.FindDisplay(settings.Display, _log));
                SDL_SetWindowPosition(sdl.Pointer, centered, centered);
            }

            if (isMoving || settings.Mode != old.Mode)
                SetMode(sdl, settings.Mode);

            if (settings.IsResizable != old.IsResizable)
                SDL_SetWindowResizable(sdl.Pointer, settings.IsResizable);
        }
    }

    // The window's mode, display and resizability, as its settings give them.
    private readonly record struct Placement(WindowMode Mode, int Display, bool IsResizable);
}
