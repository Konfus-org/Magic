using System.Drawing;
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

namespace Magic.Graphics.Output;

/// <summary>
/// Saves the screenshots that were asked for: the window as a PNG, or the light of its views as a PFM.
/// </summary>
/// <remarks>
/// Each frame saves one screenshot at most. A screenshot that asks for a debug view waits one frame, which draws
/// that view. Render thread, but for <see cref="Capture"/>.
/// </remarks>
internal sealed class Screenshots
{
    private readonly IFileSystem _files;

    private readonly EventCoordinator _events;

    private readonly GpuResources _gpu;

    private readonly DebugViews _debugViews;

    // The shaders that fill a picture with black, behind its views.
    private readonly DrawShaders _black;

    private readonly Log _log;

    // The paths of the screenshots that wait for a frame to take them, the oldest first. Another thread asks, and
    // no frame may lose an ask.
    private readonly Channel<(string Path, string? View)> _asked = Channel.CreateUnbounded<(string, string?)>(
        new UnboundedChannelOptions { SingleReader = true }
    );

    // What this frame shows in the window, in the order that it draws: each view's light, its output and its part of
    // the window. The light is the picture after a gem that resolves it, before the post effects: what the viewer
    // sees. Without a gem that resolves it, it is the lit picture.
    private readonly List<(GpuTexture Light, GpuTexture Output, Rectangle Section)> _views = [];

    // The size of the picture that the sections of _views are parts of.
    private Size _windowSize;

    // What the light of each view of the window is multiplied by, which an HDR screenshot takes out again.
    private float _exposure;

    // The frame that _views are of, as GpuResources.Frame counts it.
    private ulong _frame;

    internal Screenshots(
        IFileSystem files,
        EventCoordinator events,
        GpuResources gpu,
        DebugViews debugViews,
        DrawShaders black,
        Log log
    )
    {
        _files = files;
        _events = events;
        _gpu = gpu;
        _debugViews = debugViews;
        _black = black;
        _log = log;
    }

    /// <summary>
    /// Asks for a screenshot at <paramref name="path"/>, which a later frame saves. That frame draws the debug view
    /// with the key <paramref name="view"/>, or the view that shows when there is none.
    /// </summary>
    /// <remarks>
    /// Any thread.
    /// </remarks>
    internal void Capture(string path, string? view = null) => _asked.Writer.TryWrite((path, view));

    /// <summary>
    /// Adds a view that this frame shows in the window: its light, its output, and its section of a picture of the
    /// size <paramref name="windowSize"/>.
    /// </summary>
    internal void AppendToCapture(
        GpuTexture light,
        GpuTexture output,
        Rectangle section,
        Size windowSize,
        float exposure
    )
    {
        // The views of a frame that did not end are gone with it: its pictures may be transient textures.
        if (_frame != _gpu.Frame)
            _views.Clear();

        _frame = _gpu.Frame;
        _views.Add((light, output, section));
        _windowSize = windowSize;
        _exposure = exposure;
    }

    /// <summary>
    /// The end of the frame: copies <paramref name="window"/> for the screenshot that waits the longest, and writes it
    /// once the GPU is done.
    /// </summary>
    /// <remarks>
    /// An HDR screenshot, and one without a window, puts the views of the window together itself. A screenshot that
    /// the frame cannot take goes behind the others, so a later frame tries it again and it holds none of them up.
    /// </remarks>
    internal void FinalizeCapture(in RenderFrame frame, RenderGraph graph, GpuTexture window)
    {
        // The frame drew the view of the oldest screenshot when the frame before said so.
        bool isDrawn =
            _asked.Reader.TryPeek(out (string Path, string? View) asked) && asked.View == _debugViews.Captured;
        if (isDrawn && _asked.Reader.TryRead(out asked) && !TrySave(frame, graph, window, asked.Path))
            _asked.Writer.TryWrite(asked);

        _debugViews.Captured = _asked.Reader.TryPeek(out (string Path, string? View) next) ? next.View : null;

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

    private bool TrySave(in RenderFrame frame, RenderGraph graph, GpuTexture window, string path)
    {
        bool isHdr = path.EndsWith(".pfm", StringComparison.OrdinalIgnoreCase);
        GpuTexture shot = isHdr || window.IsNone ? ComposeWindow(frame, graph, isHdr) : window;
        if (shot.IsNone)
            return false;

        TextureDescription description = _gpu.GetDescription(shot);
        int texelBytes = isHdr ? 8 : 4;
        GpuBuffer readback = graph.GetBuffer(
            frame,
            new BufferDescription(
                isHdr ? CoreResources.HdrScreenshot : CoreResources.Screenshot,
                (long)description.Width * description.Height * texelBytes,
                BufferUsages.Readback
            )
        );
        if (frame.LacksResource)
            return false;

        graph.ReadBack(shot, readback, RenderStage.Cover);
        SaveAsync(readback, path, description, isHdr, _exposure).FireAndForget(_log);

        return true;
    }

    // Puts the light of each view of the window, or its output, in its section of one picture, as the window shows
    // them. A section that no view draws is black.
    // Returns: The picture, or none when no view draws into the window or it was not made.
    private GpuTexture ComposeWindow(in RenderFrame frame, RenderGraph graph, bool isHdr)
    {
        if (_views.Count == 0)
            return GpuTexture.None;

        GpuTexture composed = graph.GetTransientTexture(
            frame,
            new TextureDescription(
                isHdr ? CoreResources.HdrWindow : CoreResources.ComposedWindow,
                _windowSize.Width,
                _windowSize.Height,
                isHdr ? GpuFormat.R16G16B16A16Sfloat : GpuFormat.R8G8B8A8Srgb,
                TextureUsages.ColorTarget | TextureUsages.CopySource | TextureUsages.CopyDestination
            )
        );
        if (frame.LacksResource)
            return GpuTexture.None;

        Rendering.FillBlack(graph, _black, composed, RenderStage.Cover);
        foreach ((GpuTexture light, GpuTexture output, Rectangle section) in _views)
        {
            graph.Blit(isHdr ? light : output, composed, section, TextureFilter.Linear, RenderStage.Cover);
        }

        return composed;
    }

    // Writes what was read back to path once the GPU is done with it. An HDR screenshot is a PFM
    // of the light before the exposure. Another is a PNG of the picture, opaque as the window shows it.
    private async Task SaveAsync(GpuBuffer readback, string path, TextureDescription shot, bool isHdr, float exposure)
    {
        Result<ReadOnlyMemory<byte>> pixels = await _gpu.ReadBackAsync(
                readback,
                0,
                shot.Width * shot.Height * (isHdr ? 8 : 4),
                CancellationToken.None
            )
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
