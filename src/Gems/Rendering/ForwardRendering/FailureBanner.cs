using System.Drawing;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Magic.Assets;
using Magic.Graphics;
using Magic.Utils;

namespace Magic.ForwardRendering;

/// <summary>
/// Draws the frame's render failures over the top of the window, one line each, as "Shader failed: Surfaces are not
/// shaded".
/// </summary>
/// <remarks>
/// A post effect's failure shows as a frame round the window and a line along its bottom. The banner draws in the
/// overlay stage, after the picture is on the window. It draws nothing while nothing failed, or while its own shaders
/// are not built. Its shader is in the gem's assembly, registered at its asset path; a file at that path replaces it.
/// Render thread.
/// </remarks>
internal sealed class FailureBanner : Disposable
{
    /// <summary>
    /// The asset path of the banner's shader, and the name of the assembly's resource that holds it.
    /// </summary>
    private const string ShaderPath = "Shaders/FailureBanner.slang";

    /// <summary>
    /// The most lines drawn; the last says how many more there are when there are more.
    /// </summary>
    private const int MaxLines = 8;

    /// <summary>
    /// A line's words, <c>FailureBanner.slang</c>'s: the kind and the length of the text, then the text, 4 character
    /// codes in each.
    /// </summary>
    private const int LineWords = 32;

    /// <summary>
    /// A line's height in window pixels: 11 dots of the font, each 2 pixels.
    /// </summary>
    private const int LinePixels = 22;

    /// <summary>
    /// The words of each kind, by its value.
    /// </summary>
    private static readonly string[] _kinds = ["Pass", "Resource", "Shader", "Sky", "Weather", "Post effect"];

    /// <summary>
    /// Each printable ASCII character, 32 to 126: the line that the <c>ForwardRendering.BannerFont</c> debug view shows.
    /// </summary>
    private static readonly string _font = string.Create(
        95,
        0,
        static (text, _) =>
        {
            for (int i = 0; i < text.Length; i++)
            {
                text[i] = (char)(32 + i);
            }
        }
    );

    private readonly IGraphicsApi _gpu;
    private readonly Subscription _shader;
    private readonly DrawShaders _shaders;

    internal FailureBanner(AssetManager assets, IGraphicsApi gpu)
    {
        _gpu = gpu;

        // Registered before the shaders below find it by its path.
        _shader = assets.Register(ShaderPath, new Shader { Text = ReadShader() });
        Track(_shader);
        _shaders = new DrawShaders(
            PassShaders.GetEntry(assets, "FailureBanner", "DrawFailureBannerVertex", ShaderStage.Vertex),
            PassShaders.GetEntry(assets, "FailureBanner", "DrawFailureBannerPixel", ShaderStage.Pixel)
        )
        {
            Cull = CullMode.None,
        };
    }

    /// <summary>
    /// Records the lines of <see cref="RenderFrame.Failures"/> over the window's image. With
    /// <paramref name="showsFont"/>, a first line shows each character of the font.
    /// </summary>
    /// <remarks>
    /// It asks for the shaders every frame, so they are built before the first failure. While they are not built, or
    /// the banner's buffers are not made, it draws nothing and tells no failure, as no banner would show it.
    /// </remarks>
    internal void Record(RenderGraph graph, in RenderFrame frame, bool showsFont)
    {
        if (_gpu.GetState(_shaders.Vertex, _shaders.Pixel) != GpuState.Ready)
            return;

        ReadOnlySpan<(RenderFailure Kind, string What)> failures = frame.Failures;
        GpuTexture target = _gpu.WindowTarget;
        if ((failures.IsEmpty && !showsFont) || target.IsNone)
            return;

        Result<GpuBuffer> lines = _gpu.GetBuffer(new("Failure banner", (MaxLines + 1) * LineWords * sizeof(uint)));
        Result<GpuBuffer> indices = _gpu.GetBuffer(new("Failure banner indices", 3 * sizeof(uint), BufferUsages.Index));
        if (!lines.Ok || !indices.Ok)
            return;

        // The lines over the top, and after them the first post effect's line, when one failed.
        int top = 0;
        int post = -1;
        for (int i = 0; i < failures.Length; i++)
        {
            if (failures[i].Kind != RenderFailure.PostEffect)
                top++;
            else if (post < 0)
                post = i;
        }

        int font = showsFont ? 1 : 0;
        int count = Math.Min(top + font, MaxLines);
        Span<uint> words = graph.Upload<uint>(lines.Value, (count + (post < 0 ? 0 : 1)) * LineWords);

        // Lines not staged draw no banner in this frame; the next frame writes its own.
        if (words.IsEmpty)
            return;
        if (showsFont)
            WriteText(words[..LineWords], RenderFailure.Pass, _font);

        int written = font;
        for (int i = 0; written < count; i++)
        {
            if (failures[i].Kind == RenderFailure.PostEffect)
                continue;

            Span<uint> line = words.Slice(written * LineWords, LineWords);
            if (written == MaxLines - 1 && top + font > MaxLines)
                WriteMore(line, failures[i].Kind, top + font - written);
            else
                WriteLine(line, failures[i].Kind, failures[i].What);

            written++;
        }

        if (post >= 0)
            WriteLine(words.Slice(count * LineWords, LineWords), RenderFailure.PostEffect, failures[post].What);

        // The scissor keeps the draw to the top lines, or, with a post effect's line, the shader to its frame and line.
        if (!graph.Upload<uint>(indices.Value, [0, 1, 2]))
            return;

        TextureDescription window = _gpu.GetDescription(target);
        Rectangle drawn =
            post < 0
                ? new Rectangle(0, 0, window.Width, Math.Min(count * LinePixels, window.Height))
                : new Rectangle(0, 0, window.Width, window.Height);
        GpuConstants constants = new(
            lines.Value.Id,
            BitConverter.SingleToUInt32Bits((float)frame.AppSec),
            (uint)count,
            post < 0 ? 0 : (uint)window.Width | ((uint)window.Height << 16)
        );
        graph
            .Draw(
                "Failure banner",
                _shaders,
                new GpuRenderTargets { Colors = [new GpuTarget { Texture = target }] },
                constants,
                RenderStage.Overlay
            )
            .Reads(lines.Value)
            .DrawIndexed(
                indices.Value,
                [
                    new IndexedDraw
                    {
                        Scissor = drawn,
                        Constants = constants,
                        IndexCount = 3,
                    },
                ]
            );
    }

    /// <summary>
    /// Reads the banner's shader, as the build put it in the assembly.
    /// </summary>
    private static string ReadShader()
    {
        using Stream stream =
            typeof(FailureBanner).Assembly.GetManifestResourceStream(ShaderPath)
            ?? throw new InvalidOperationException($"The renderer's assembly holds no {ShaderPath}.");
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
        length = Write(text, length, what);
        line[0] = (uint)kind | ((uint)length << 8);
    }

    /// <summary>
    /// Writes <paramref name="text"/> alone, cut short where the line is full.
    /// </summary>
    private static void WriteText(Span<uint> line, RenderFailure kind, string text)
    {
        int length = Write(MemoryMarshal.AsBytes(line[1..]), 0, text);
        line[0] = (uint)kind | ((uint)length << 8);
    }

    /// <summary>
    /// Writes "and N more", in the colour of the first failure not drawn.
    /// </summary>
    private static void WriteMore(Span<uint> line, RenderFailure kind, int more)
    {
        Span<byte> text = MemoryMarshal.AsBytes(line[1..]);
        int length = Write(text, 0, "and ");
        _ = more.TryFormat(text[length..], out int digits, provider: CultureInfo.InvariantCulture);
        length = Write(text, length + digits, " more");
        line[0] = (uint)kind | ((uint)length << 8);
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
