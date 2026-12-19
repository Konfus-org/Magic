using System.Drawing;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Magic.Graphics.Api;
using Magic.Graphics.Graph;
using Magic.Graphics.Resources;
using Magic.Graphics.Shaders;
using Magic.Graphics.Steps;
using Magic.Media;
using Magic.Utils;

namespace Magic.Graphics.Output;

/// <summary>
/// Draws the frame's render failures over the top of the window, one line each, as "Shader failed: Surfaces are not
/// shaded".
/// </summary>
/// <remarks>
/// The banner draws in the overlay stage, after the picture is on the window. It draws nothing while nothing failed,
/// or while its own shaders are not built. Its shader and the font that it imports are in Core's assembly, registered
/// at their asset paths; a file at that path replaces it. Render thread.
/// </remarks>
internal sealed class FailureBanner : Disposable
{
    /// <summary>
    /// The asset path of the banner's shader, and the name of the assembly's resource that holds it.
    /// </summary>
    private const string ShaderPath = "Magic/Shaders/FailureBanner.slang";

    /// <summary>
    /// The asset path of the font that the banner's shader and <c>World/Failures.slang</c> import, and the
    /// name of the assembly's resource that holds it.
    /// </summary>
    private const string FontPath = "Magic/Shaders/Core/Font.slang";

    /// <summary>
    /// The most lines drawn; the last says how many more there are when there are more.
    /// </summary>
    private const int MaxLines = 8;

    /// <summary>
    /// A line's words, <c>FailureBanner.slang</c>'s: the length of the text, then the text, 4 character codes in
    /// each.
    /// </summary>
    private const int LineWords = 32;

    /// <summary>
    /// A line's height in window pixels: 11 dots of the font, each 2 pixels.
    /// </summary>
    private const int LinePixels = 22;

    /// <summary>
    /// The words of each kind, by its value.
    /// </summary>
    private static readonly string[] _kinds = ["Pass", "Resource", "Shader"];

    private readonly GpuResources _gpu;
    private readonly DrawShaders _shaders;

    internal FailureBanner(Assets assets, GpuResources gpu)
    {
        _gpu = gpu;

        // Registered before the shaders below find it by its path.
        Track(assets.Register(FontPath, new Shader { Text = ReadShader(FontPath) }));
        Track(assets.Register(ShaderPath, new Shader { Text = ReadShader(ShaderPath) }));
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
        if (_gpu.GetState(_shaders.Vertex, _shaders.Pixel) != GpuState.Ready)
            return;

        ReadOnlySpan<(RenderFailure Kind, string What)> failures = frame.Failures;
        GpuTexture target = _gpu.WindowTarget;
        if (failures.IsEmpty || target.IsNone)
            return;

        Result<GpuBuffer> lines = _gpu.GetBuffer(new("Failure banner", MaxLines * LineWords * sizeof(uint)));
        if (!lines.Ok)
            return;

        int count = Math.Min(failures.Length, MaxLines);
        Span<uint> words = _gpu.Upload<uint>(lines.Value, count * LineWords);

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
                "Failure banner",
                _shaders,
                new GpuRenderTargets { Color = new GpuTarget { Texture = target } },
                constants,
                RenderStage.Overlay
            )
            .Reads(lines.Value)
            .DrawTriangle(drawn);
    }

    /// <summary>
    /// Reads the shader at <paramref name="path"/>, as the build put it in the assembly.
    /// </summary>
    private static string ReadShader(string path)
    {
        using Stream stream =
            typeof(FailureBanner).Assembly.GetManifestResourceStream(path)
            ?? throw new InvalidOperationException($"Core's assembly holds no {path}.");
        using StreamReader reader = new(stream);

        return reader.ReadToEnd();
    }

    /// <summary>
    /// Writes "Kind failed: what", as the log writes it, cut short where the line is full.
    /// </summary>
    private static void WriteLine(Span<uint> line, RenderFailure kind, string what)
    {
        Span<byte> text = MemoryMarshal.AsBytes(line[1..]);
        int length = Write(text, 0, _kinds[(int)kind]);
        length = Write(text, length, " failed: ");
        line[0] = (uint)Write(text, length, what);
    }

    /// <summary>
    /// Writes "and N more".
    /// </summary>
    private static void WriteMore(Span<uint> line, int more)
    {
        Span<byte> text = MemoryMarshal.AsBytes(line[1..]);
        int length = Write(text, 0, "and ");
        _ = more.TryFormat(text[length..], out int digits, provider: CultureInfo.InvariantCulture);
        line[0] = (uint)Write(text, length + digits, " more");
    }

    /// <summary>
    /// Writes <paramref name="part"/>'s character codes from <paramref name="at"/> on, as many as fit and up to its
    /// first that is not ASCII.
    /// </summary>
    /// <returns>Where the text ends.</returns>
    private static int Write(Span<byte> text, int at, string part)
    {
        _ = Ascii.FromUtf16(part, text[at..], out int written);

        return at + written;
    }
}
