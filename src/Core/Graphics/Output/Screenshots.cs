using System.Runtime.InteropServices;
using System.Threading.Channels;
using Magic.Debugging;
using Magic.Events;
using Magic.Files;
using Magic.Graphics.Api;
using Magic.Graphics.Graph;
using Magic.Graphics.Steps;
using Magic.Media;
using Magic.Threading;
using Magic.Utils;
using Magic.Worlds;

namespace Magic.Graphics.Output;

/// <summary>
/// Saves the screenshots that were asked for: the window as a PNG, or the light of its views as a PFM.
/// </summary>
/// <remarks>
/// Each frame saves one screenshot at most. A screenshot that asks for a debug view waits one frame, which draws
/// that view. The window is held for that frame, so it keeps the picture of the frame before. Render thread, but for
/// <see cref="Capture"/> and <see cref="CaptureAsked"/>.
/// </remarks>
internal sealed class Screenshots
{
    private readonly IFileSystem _files;

    private readonly EventCoordinator _events;

    private readonly RenderGraph _graph;

    private readonly DebugViews _debugViews;

    // The shaders that fill a picture with black, behind its views.
    private readonly DrawShaders _black;

    private readonly Log _log;

    // The paths of the screenshots that wait for a frame to take them, the oldest first. Another thread asks, and
    // no frame may lose an ask.
    private readonly Channel<(string Path, string? View)> _asked = Channel.CreateUnbounded<(string, string?)>(
        new UnboundedChannelOptions { SingleReader = true }
    );

    // What this frame shows in the window, in the order that it draws.
    private readonly List<ShownView> _views = [];

    // The frame that _views are of, as GpuResources.Frame counts it.
    private ulong _frame;

    // The key of the debug view that the oldest screenshot asks for, which the frame that starts draws; null when
    // it asks for none.
    private string? _viewKey;

    internal Screenshots(
        IFileSystem files,
        EventCoordinator events,
        RenderGraph graph,
        DebugViews debugViews,
        Assets assets,
        Log log
    )
    {
        _files = files;
        _events = events;
        _graph = graph;
        _debugViews = debugViews;
        _black = DrawShaders.CreateFullscreen(assets, "Magic/Core/Output", "DrawCoverPixel");
        _log = log;
    }

    /// <summary>
    /// The debug view that the frame that starts draws: the one that the oldest screenshot asks for, else the one
    /// that shows. Null for the finished picture.
    /// </summary>
    internal DebugView? DrawnView => _viewKey is { } key ? _debugViews.Find(key) : _debugViews.ShownView;

    /// <summary>
    /// Asks for a screenshot at <paramref name="path"/>, which a later frame saves. That frame draws the debug view
    /// with the key <paramref name="view"/>, or the view that shows when there is none.
    /// </summary>
    /// <remarks>
    /// Any thread.
    /// </remarks>
    internal void Capture(string path, string? view = null) => _asked.Writer.TryWrite((path, view));

    /// <summary>
    /// Asks for each screenshot that an event of <paramref name="frame"/> requests.
    /// </summary>
    /// <remarks>
    /// Game thread.
    /// </remarks>
    internal void CaptureAsked(in Frame frame)
    {
        foreach (ScreenshotRequested asked in frame.Events.Get<ScreenshotRequested>())
        {
            Capture(asked.Path, asked.View);
        }
    }

    /// <summary>
    /// Adds a view that this frame shows in the window.
    /// </summary>
    internal void AppendToCapture(in RenderFrame _, RenderGraph graph, in ShownView view)
    {
        // The views of a frame that did not end are gone with it: its pictures may be transient textures.
        ulong frame = graph.Gpu?.Frame ?? 0;
        if (_frame != frame)
            _views.Clear();

        _frame = frame;
        _views.Add(view);
    }

    /// <summary>
    /// The end of the frame: copies the window for the screenshot that waits the longest, and writes it once the GPU
    /// is done.
    /// </summary>
    /// <remarks>
    /// An HDR screenshot, and one without a window, puts the views of the window together itself. A screenshot that
    /// the frame cannot take goes behind the others, so a later frame tries it again and it holds none of them up.
    /// </remarks>
    internal void FinalizeCapture(in RenderFrame frame, RenderGraph _)
    {
        // The frame drew the view of the oldest screenshot when the frame before said so. A held window does not
        // show the frame, so its screenshot is put together from the views.
        GpuTexture window = _graph.IsWindowHeld ? GpuTexture.None : _graph.WindowTarget;
        bool isDrawn = _asked.Reader.TryPeek(out (string Path, string? View) asked) && asked.View == _viewKey;
        if (isDrawn && _asked.Reader.TryRead(out asked) && !TrySave(frame, window, asked.Path))
            _asked.Writer.TryWrite(asked);

        // The window keeps its picture while the frame that comes draws a view that does not show.
        _viewKey = _asked.Reader.TryPeek(out (string Path, string? View) next) ? next.View : null;
        _graph.IsWindowHeld = _viewKey is not null;

        // The pictures of this frame may be transient textures, which no later frame can read.
        _views.Clear();
    }

    // The half floats of pixels as a PFM: its header, then each row's red, green and blue as
    // 32-bit floats, from the bottom row up.
    private static byte[] ToPfm(ReadOnlyMemory<byte> pixels, int width, int height, float exposure)
    {
        byte[] header = System.Text.Encoding.ASCII.GetBytes($"PF\n{width} {height}\n-1.0\n");
        byte[] file = new byte[header.Length + (width * height * 12)];
        header.CopyTo(file, 0);
        ReadOnlySpan<Half> halves = MemoryMarshal.Cast<byte, Half>(pixels.Span);
        Span<float> floats = MemoryMarshal.Cast<byte, float>(file.AsSpan(header.Length));
        for (int y = 0; y < height; y++)
        {
            ReadOnlySpan<Half> from = halves.Slice((height - 1 - y) * width * 4, width * 4);
            Span<float> into = floats.Slice(y * width * 3, width * 3);
            for (int x = 0; x < width; x++)
            {
                into[x * 3] = (float)from[x * 4] / exposure;
                into[(x * 3) + 1] = (float)from[(x * 4) + 1] / exposure;
                into[(x * 3) + 2] = (float)from[(x * 4) + 2] / exposure;
            }
        }

        return file;
    }

    // The texels of pixels, which are in format, as opaque RGBA.
    private static byte[] ToOpaqueRgba(ReadOnlyMemory<byte> pixels, GpuFormat format)
    {
        bool isBgra = format is GpuFormat.B8G8R8A8Srgb or GpuFormat.B8G8R8A8Unorm;
        byte[] rgba = pixels.ToArray();
        for (int i = 0; i < rgba.Length; i += 4)
        {
            if (isBgra)
                (rgba[i], rgba[i + 2]) = (rgba[i + 2], rgba[i]);

            rgba[i + 3] = byte.MaxValue;
        }

        return rgba;
    }

    private bool TrySave(in RenderFrame frame, GpuTexture window, string path)
    {
        bool isHdr = path.EndsWith(".pfm", StringComparison.OrdinalIgnoreCase);
        GpuTexture shot = isHdr || window.IsNone ? ComposeWindow(frame, isHdr) : window;
        if (shot.IsNone)
            return false;

        TextureDescription description = _graph.GetDescription(shot);
        int texelBytes = isHdr ? 8 : 4;
        GpuBuffer readback = _graph.GetBuffer(
            frame,
            new BufferDescription(
                isHdr ? CoreResources.HdrScreenshot : CoreResources.Screenshot,
                (long)description.Width * description.Height * texelBytes,
                BufferUsages.Readback
            )
        );
        if (frame.LacksResource)
            return false;

        _graph.ReadBack(shot, readback, RenderStage.Cover);
        // An HDR screenshot takes the exposure out of the light again.
        SaveAsync(readback, path, description, isHdr, isHdr ? _views[^1].Exposure : 1).FireAndForget(_log);

        return true;
    }

    // Puts the light of each view of the window, or its output, in its section of one picture, as the window shows
    // them. A section that no view draws is black.
    // Returns: The picture, or none when no view draws into the window or it was not made.
    private GpuTexture ComposeWindow(in RenderFrame frame, bool isHdr)
    {
        if (_views.Count == 0)
            return GpuTexture.None;

        GpuTexture composed = _graph.GetTransientTexture(
            frame,
            new TextureDescription(
                isHdr ? CoreResources.HdrWindow : CoreResources.ComposedWindow,
                _views[0].WindowSize.Width,
                _views[0].WindowSize.Height,
                isHdr ? GpuFormat.R16G16B16A16Sfloat : GpuFormat.R8G8B8A8Srgb,
                TextureUsages.ColorTarget | TextureUsages.CopySource | TextureUsages.CopyDestination
            )
        );
        if (frame.LacksResource)
            return GpuTexture.None;

        Rendering.FillBlack(_graph, _black, composed, RenderStage.Cover);
        foreach (ShownView view in _views)
        {
            _graph.Blit(
                isHdr ? view.Light : view.Output,
                composed,
                view.Section,
                TextureFilter.Linear,
                RenderStage.Cover
            );
        }

        return composed;
    }

    // Writes what was read back to path once the GPU is done with it. An HDR screenshot is a PFM
    // of the light before the exposure. Another is a PNG of the picture, opaque as the window shows it.
    private async Task SaveAsync(GpuBuffer readback, string path, TextureDescription shot, bool isHdr, float exposure)
    {
        Result<ReadOnlyMemory<byte>> pixels = await _graph
            .ReadBackAsync(readback, 0, shot.Width * shot.Height * (isHdr ? 8 : 4), CancellationToken.None)
            .ConfigureAwait(false);
        if (!pixels.Ok)
        {
            FailScreenshot(path, pixels.Error);

            return;
        }

        byte[] file = isHdr
            ? ToPfm(pixels.Value, shot.Width, shot.Height, exposure)
            : Png.Encode(ToOpaqueRgba(pixels.Value, shot.Format), shot.Width, shot.Height);
        Result written = await _files.WriteBytesAsync(path, file, CancellationToken.None).ConfigureAwait(false);
        if (written.Ok)
            _events.Publish(new ScreenshotSaved(path));
        else
            FailScreenshot(path, written.Error);
    }

    // Says in the log and to the part that asked why the screenshot at path is not there. Any thread.
    private void FailScreenshot(string path, string error)
    {
        _log.Error($"The screenshot {path} was not saved: {error}");
        _events.Publish(new ScreenshotFailed(path, error));
    }
}
