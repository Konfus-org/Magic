using System.Drawing;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Magic.Graphics.Api;
using Magic.Graphics.Graph;
using Magic.Graphics.Shaders;
using Magic.Graphics.Steps;
using Magic.Media;
using Magic.Utils;

namespace Magic.Graphics.Output;

/// <summary>
/// Draws the frame's render failures over the top of the window, one line each, as "Shader failed: Surfaces were
/// not shaded".
/// </summary>
/// <remarks>
/// The banner draws in the overlay stage, after the picture is on the window. It draws nothing while nothing failed,
/// or while its own shaders are not built. Its shader and the font that it imports are in Magic's built-in
/// <c>Resources/</c>, so a run with no such folder draws no banner. Render thread.
/// </remarks>
internal sealed class FailureBanner
{
    // The most lines drawn; the last says how many more there are when there are more.
    private const int MaxLines = 8;

    // A line's words, FailureBanner.slang's: the length of the text, then the text, 4 character codes in
    // each.
    private const int LineWords = 32;

    // A line's height in window pixels: 11 dots of the font, each 2 pixels.
    private const int LinePixels = 22;

    // The words of each kind, by its value.
    private static readonly string[] _kinds = ["Pass", "Resource", "Shader"];

    private readonly GpuResources _gpu;
    private readonly DrawShaders _shaders;

    internal FailureBanner(Assets assets, GpuResources gpu)
    {
        _gpu = gpu;
        _shaders = new DrawShaders(
            ShaderEntry.Create(assets, "Magic/FailureBanner", "DrawFailureBannerVertex", ShaderStage.Vertex),
            ShaderEntry.Create(assets, "Magic/FailureBanner", "DrawFailureBannerPixel", ShaderStage.Pixel)
        )
        {
            Cull = CullMode.None,
        };
    }

    /// <summary>
    /// Records the lines of <see cref="RenderFrame.Failures"/> over the window's image.
    /// </summary>
    /// <remarks>
    /// It asks for the shaders every frame, so they are built before the first failure. While they are not built, or
    /// the banner's buffer is not made, it draws nothing and tells no failure, as no banner would show it.
    /// </remarks>
    internal void Record(RenderGraph graph, in RenderFrame frame)
    {
        if (!_gpu.GetState(_shaders.Vertex, _shaders.Pixel).IsUsable)
            return;

        ReadOnlySpan<(RenderFailureKind Kind, string What)> failures = frame.Failures;
        GpuTexture target = _gpu.WindowTarget;
        if (failures.IsEmpty || target.IsNone)
            return;

        Result<GpuBuffer> lines = _gpu.TryGetBuffer(
            new(CoreResources.FailureBanner, MaxLines * LineWords * sizeof(uint))
        );
        if (!lines.Ok)
            return;

        int count = Math.Min(failures.Length, MaxLines);
        Span<uint> words = _gpu.Upload<uint>(frame, lines.Value, count * LineWords);

        // Lines not staged draw no banner in this frame; the next frame writes its own.
        if (words.IsEmpty)
            return;

        for (int written = 0; written < count; written++)
        {
            Span<uint> line = words.Slice(written * LineWords, LineWords);
            if (written == MaxLines - 1 && failures.Length > MaxLines)
                WriteMore(line, failures.Length - written);
            else
                WriteLine(line, failures[written].Kind, failures[written].What);
        }

        // The scissor keeps the draw to the lines.
        TextureDescription window = _gpu.GetDescription(target);
        Rectangle drawn = new(0, 0, window.Width, Math.Min(count * LinePixels, window.Height));
        GpuConstants constants = new(lines.Value.Id, BitConverter.SingleToUInt32Bits((float)frame.AppSec), (uint)count);
        graph
            .Draw(
                "Draw failure banner",
                _shaders,
                new GpuRenderTargets { Color = new GpuTarget { Texture = target } },
                constants,
                RenderStage.Overlay
            )
            .Reads(lines.Value)
            .DrawTriangle(drawn);
    }

    // Writes "Kind failed: what", as the log writes it, cut short where the line is full.
    private static void WriteLine(Span<uint> line, RenderFailureKind kind, string what)
    {
        Span<byte> text = MemoryMarshal.AsBytes(line[1..]);
        int length = Write(text, 0, _kinds[(int)kind]);
        length = Write(text, length, " failed: ");
        line[0] = (uint)Write(text, length, what);
    }

    // Writes "and N more".
    private static void WriteMore(Span<uint> line, int more)
    {
        Span<byte> text = MemoryMarshal.AsBytes(line[1..]);
        int length = Write(text, 0, "and ");
        _ = more.TryFormat(text[length..], out int digits, provider: CultureInfo.InvariantCulture);
        line[0] = (uint)Write(text, length + digits, " more");
    }

    // Writes part's character codes from at on, as many as fit and up to its
    // first that is not ASCII.
    // Returns: Where the text ends.
    private static int Write(Span<byte> text, int at, string part)
    {
        _ = Ascii.FromUtf16(part, text[at..], out int written);

        return at + written;
    }
}
