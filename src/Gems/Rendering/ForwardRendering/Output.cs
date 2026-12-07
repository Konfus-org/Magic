using System.Drawing;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using Magic.Assets;
using Magic.Debugging;
using Magic.Files;
using Magic.Graphics;
using Magic.Threading;
using Magic.Utils;

namespace Magic.ForwardRendering;

/// <summary>
/// What the output pass shows, as <c>ForwardRendering/Output.slang</c>'s <c>OutputMode</c>.
/// </summary>
internal enum OutputMode : uint
{
    Display,
    Clamped,
    Raw,
    Depth,
    Velocity,

    /// <summary>
    /// A part of the surface that is a value, stored as it is in the sRGB target.
    /// </summary>
    RawValue,
}

/// <summary>
/// The twin of <c>OutputConstants</c> in <c>ForwardRendering/Output.slang</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct OutputConstants
{
    public uint Source;
    public uint Sampler;
    public uint Mode;
    public float Near;
    public float DepthFar;
    public uint Pad0;
    public uint Pad1;
    public uint Pad2;
}

/// <summary>
/// A draw of one triangle over the whole target, Bevy's full-screen triangle, with a pixel shader of
/// <c>ForwardRendering/Output.slang</c>.
/// </summary>
internal sealed class Fullscreen(AssetManager assets, IGraphicsApi gpu)
{
    private readonly ShaderEntry _vertex = PassShaders.GetEntry(
        assets,
        "ForwardRendering/Output",
        "DrawFullscreenVertex",
        ShaderStage.Vertex
    );

    private readonly AssetManager _assets = assets;

    public GpuBuffer Indices { get; private set; }

    /// <summary>
    /// The one draw of the triangle over <paramref name="scissor"/>.
    /// </summary>
    public static IndexedDraw GetDraw(Rectangle scissor, GpuConstants constants) =>
        new()
        {
            Scissor = scissor,
            Constants = constants,
            IndexCount = 3,
        };

    public DrawShaders GetShaders(string pixel, BlendMode blend) =>
        GetShaders(PassShaders.GetEntry(_assets, "ForwardRendering/Output", pixel, ShaderStage.Pixel), blend);

    /// <summary>
    /// The shaders of the triangle with a pixel shader of another module.
    /// </summary>
    public DrawShaders GetShaders(ShaderEntry pixel, BlendMode blend) =>
        new(_vertex, pixel) { Blend = blend, Cull = CullMode.None };

    /// <summary>
    /// Asks for the three indices of the triangle, and copies them, which costs 16 bytes a frame.
    /// </summary>
    public bool Prepare(RenderGraph graph)
    {
        Result<GpuBuffer> indices = gpu.GetBuffer(
            new BufferDescription("Fullscreen indices", 16, BufferUsages.Index | BufferUsages.Storage)
        );
        if (!indices.Ok)
            return false;

        Indices = indices.Value;

        return graph.Upload<uint>(Indices, [0, 1, 2, 0]);
    }
}

/// <summary>
/// Clears targets with no draw: a pass whose targets clear as it begins, and that draws nothing.
/// </summary>
internal sealed class Clears(AssetManager assets, IGraphicsApi gpu)
{
    private readonly Fullscreen _fullscreen = new(assets, gpu);

    public void Clear(RenderGraph graph, in GpuRenderTargets targets, RenderStage stage)
    {
        if (!_fullscreen.Prepare(graph))
            return;

        DrawShaders shaders = _fullscreen.GetShaders("EncodeOutputPixel", BlendMode.Opaque) with
        {
            Depth = targets.Depth is null ? DepthMode.None : DepthMode.Always,
        };
        graph.Draw("Clear", shaders, targets, new GpuConstants(0), stage).DrawIndexed(_fullscreen.Indices, []);
    }
}

/// <summary>
/// Shows each view in its part of the window or its render texture, and draws the cover of a load over the window. It
/// saves the screenshots asked for.
/// </summary>
/// <remarks>
/// The window is filled with black before the views, so a part that no view draws is black. Render thread.
/// </remarks>
internal sealed class Output(AssetManager assets, IGraphicsApi gpu, Textures textures, IFileSystem files)
{
    private readonly Fullscreen _fullscreen = new(assets, gpu);

    private readonly List<string> _screenshots = [];

    /// <summary>
    /// The screenshots asked for on the game thread, which no frame may lose.
    /// </summary>
    private readonly Channel<string> _asked = Channel.CreateUnbounded<string>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = true }
    );

    private readonly List<GpuTexture> _viewOutputs = [];

    /// <summary>
    /// The first view's picture after the temporal gem, before the post effects, and its exposure, for an HDR
    /// screenshot: what the viewer sees, in nits. Without a temporal gem, the lit picture.
    /// </summary>
    private (GpuTexture Color, float Exposure) _firstLit;

    private float _coverOpacity;

    private GpuTexture _window;

    /// <summary>
    /// Takes the screenshots that the frame's events ask for. Game thread.
    /// </summary>
    public void Ask(in Projects.Frame frame)
    {
        foreach (Events.ScreenshotRequested asked in frame.Events.Get<Events.ScreenshotRequested>())
        {
            _asked.Writer.TryWrite(asked.Path);
        }
    }

    /// <summary>
    /// The size of the picture: the setting's, or the window's, or 1280 by 720 without a window.
    /// </summary>
    public Size GetWindowSize(ForwardRenderingSettings settings)
    {
        if (settings.Resolution.Width > 0 && settings.Resolution.Height > 0)
            return settings.Resolution;

        if (gpu.WindowTarget.IsNone)
            return new Size(1280, 720);

        TextureDescription window = gpu.GetDescription(gpu.WindowTarget);

        return new Size(window.Width, window.Height);
    }

    /// <summary>
    /// Takes the frame's screenshots and cover, and fills the window with black before the views draw.
    /// </summary>
    public void Prepare(SceneFrame scene, RenderGraph graph, in RenderFrame frame)
    {
        while (_asked.Reader.TryRead(out string? path))
        {
            _screenshots.Add(path);
        }

        _coverOpacity = scene.CoverOpacity;
        _viewOutputs.Clear();
        _window = gpu.WindowTarget;
        if (!_fullscreen.Prepare(graph))
        {
            frame.Fail(RenderFailure.Resource, "The window is not drawn", "the full-screen triangle was not made.");

            return;
        }

        if (_window.IsNone)
            return;

        TextureDescription window = gpu.GetDescription(_window);
        DrawShaders shaders = _fullscreen.GetShaders("DrawCoverPixel", BlendMode.Opaque);
        Result<GpuBuffer> black = gpu.GetBuffer(new BufferDescription("Window black", 16));
        if (!black.Ok || !graph.Upload(black.Value, [new Vector4(0, 0, 0, 1)]))
            return;

        graph
            .Draw(
                "Window black",
                shaders,
                new GpuRenderTargets { Colors = [new GpuTarget { Texture = _window, Load = TargetLoad.Discard }] },
                new GpuConstants(black.Value.Id),
                RenderStage.Prepare
            )
            .Reads(black.Value)
            .DrawIndexed(
                _fullscreen.Indices,
                [Fullscreen.GetDraw(new Rectangle(0, 0, window.Width, window.Height), new GpuConstants(black.Value.Id))]
            );
    }

    /// <summary>
    /// Encodes the view's picture into its render texture, or into its output texture and from there into its part
    /// of the window.
    /// </summary>
    public Result Show(
        RenderGraph graph,
        in OutputInputs input,
        in ViewTarget target,
        ForwardRenderingSettings settings,
        ForwardDebugView? debug
    )
    {
        ForwardView view = input.View;

        // The finished picture, or a view of light, goes through the post effects; a view of data shows as it is.
        (GpuTexture source, OutputMode mode) = debug?.Kind switch
        {
            ForwardDebugKind.Depth => (view.Depth, OutputMode.Depth),
            ForwardDebugKind.Velocity => (view.Motion, OutputMode.Velocity),
            ForwardDebugKind.Surface => (input.Lit.Color, OutputMode.Raw),
            ForwardDebugKind.SurfaceValue => (input.Lit.Color, OutputMode.RawValue),
            ForwardDebugKind.Light or ForwardDebugKind.BannerFont or null when input.Display is { } display => (
                display.Color,
                OutputMode.Display
            ),
            ForwardDebugKind.Light or ForwardDebugKind.BannerFont or null => (
                input.Resolved?.Color ?? input.Lit.Color,
                OutputMode.Clamped
            ),
            _ => (input.Lit.Color, OutputMode.Raw),
        };

        GpuTexture into = target.RenderTexture;
        if (into.IsNone)
        {
            Result<GpuTexture> made = gpu.GetTexture(
                new TextureDescription(
                    "Output",
                    view.OutputSize.Width,
                    view.OutputSize.Height,
                    GpuFormat.R8G8B8A8Srgb,
                    TextureUsages.ColorTarget | TextureUsages.Sampled | TextureUsages.CopySource
                ),
                view.Index
            );
            if (!made.Ok)
                return Result.Failure(made.Error);

            into = made.Value;
        }

        Result<GpuBuffer> constants = gpu.GetBuffer(
            new BufferDescription("Output constants", Marshal.SizeOf<OutputConstants>()),
            view.Index
        );
        if (!constants.Ok)
            return Result.Failure(constants.Error);

        OutputConstants row = new()
        {
            Source = source.Id,
            Sampler = textures.GetSampler(TextureFilter.Linear, TextureWrap.Clamp).Id,
            Mode = (uint)mode,
            Near = view.Matrices.Near,
            DepthFar = settings.DepthViewFar,
        };
        if (!graph.Upload(constants.Value, [row]))
            return Result.Failure("the upload ring has no room for the output's constants.");

        GpuConstants header = new(constants.Value.Id);
        graph
            .Draw(
                "Output",
                _fullscreen.GetShaders("EncodeOutputPixel", BlendMode.Opaque),
                new GpuRenderTargets { Colors = [new GpuTarget { Texture = into, Load = TargetLoad.Discard }] },
                header,
                ForwardStages.Output
            )
            .Reads(source, constants.Value)
            .DrawIndexed(
                _fullscreen.Indices,
                [Fullscreen.GetDraw(new Rectangle(Point.Empty, view.OutputSize), header)]
            );
        _viewOutputs.Add(into);
        if (view.Index == 0)
            _firstLit = (input.Resolved?.Color ?? input.Lit.Color, view.Exposure);

        if (!_window.IsNone && target.RenderTexture.IsNone)
            graph.Blit(into, _window, target.Section, ForwardStages.Output, TextureFilter.Linear);

        return Result.Success();
    }

    /// <summary>
    /// Saves the screenshots asked for, then draws the cover over the window.
    /// </summary>
    public void Finish(RenderGraph graph, SceneSun? sun)
    {
        SaveScreenshots(graph);
        // The pictures of this frame may be transient textures, which no later frame can read, also when a later
        // frame does not prepare.
        _firstLit = default;
        _viewOutputs.Clear();
        if (_window.IsNone)
            return;

        TextureDescription window = gpu.GetDescription(_window);
        Rectangle all = new(0, 0, window.Width, window.Height);
        GpuRenderTargets targets = new() { Colors = [new GpuTarget { Texture = _window }] };
        if (_coverOpacity <= 0)
            return;

        // The cover is an off-white while the light that lights the world is a sun or a light alone above the
        // horizon, and black under a moon or at night.
        bool isDay =
            sun is not { } light
            || (light.Mode != Ecs.Components.DirectionalLightMode.Moon && light.Illuminance != Vector3.Zero);
        Vector3 color = isDay ? new Vector3(0.93f, 0.92f, 0.9f) : Vector3.Zero;
        Result<GpuBuffer> cover = gpu.GetBuffer(new BufferDescription("Cover", 16));
        if (!cover.Ok || !graph.Upload(cover.Value, [new Vector4(color * _coverOpacity, _coverOpacity)]))
            return;

        GpuConstants coverHeader = new(cover.Value.Id);
        graph
            .Draw(
                "Cover",
                _fullscreen.GetShaders("DrawCoverPixel", BlendMode.Alpha),
                targets,
                coverHeader,
                ForwardStages.Banner
            )
            .Reads(cover.Value)
            .DrawIndexed(_fullscreen.Indices, [Fullscreen.GetDraw(all, coverHeader)]);
    }

    /// <summary>
    /// Copies the window, or the first view's picture without a window, for each screenshot asked for, and writes
    /// it once the GPU is done.
    /// </summary>
    private void SaveScreenshots(RenderGraph graph)
    {
        if (_screenshots.Count == 0)
            return;

        string path = _screenshots[0];
        bool isHdr = path.EndsWith(".pfm", StringComparison.OrdinalIgnoreCase);
        GpuTexture shot =
            isHdr ? _firstLit.Color
            : !_window.IsNone ? _window
            : _viewOutputs.Count > 0 ? _viewOutputs[0]
            : GpuTexture.None;
        if (shot.IsNone)
            return;

        _screenshots.RemoveAt(0);
        TextureDescription description = gpu.GetDescription(shot);
        int texelBytes = isHdr ? 8 : 4;
        Result<GpuBuffer> readback = gpu.GetBuffer(
            new BufferDescription(
                isHdr ? "HDR screenshot" : "Screenshot",
                (long)description.Width * description.Height * texelBytes,
                BufferUsages.Readback
            )
        );
        if (!readback.Ok)
        {
            Log.Error($"The screenshot was not made: {readback.Error}");

            return;
        }

        graph.ReadBack(shot, readback.Value, ForwardStages.Banner);
        if (isHdr)
        {
            SaveHdrAsync(readback.Value, path, description.Width, description.Height, _firstLit.Exposure)
                .FireAndForget();

            return;
        }

        bool isBgra = description.Format is GpuFormat.B8G8R8A8Srgb or GpuFormat.B8G8R8A8Unorm;
        SaveAsync(readback.Value, path, description.Width, description.Height, isBgra).FireAndForget();
    }

    /// <summary>
    /// Writes the half floats read back to <paramref name="path"/> as a PFM of the light before the exposure, once the
    /// GPU is done with them: its header, then each row's red, green and blue as 32-bit floats, from the bottom row up.
    /// </summary>
    private async Task SaveHdrAsync(GpuBuffer readback, string path, int width, int height, float exposure)
    {
        Result<ReadOnlyMemory<byte>> pixels = await gpu.ReadBackAsync(
                readback,
                0,
                width * height * 8,
                CancellationToken.None
            )
            .ConfigureAwait(false);
        if (!pixels.Ok)
        {
            Log.Error($"The HDR screenshot could not be read back: {pixels.Error}");

            return;
        }

        byte[] header = System.Text.Encoding.ASCII.GetBytes($"PF\n{width} {height}\n-1.0\n");
        byte[] file = new byte[header.Length + (width * height * 12)];
        header.CopyTo(file, 0);
        ReadOnlySpan<Half> halves = MemoryMarshal.Cast<byte, Half>(pixels.Value.Span);
        Span<float> floats = MemoryMarshal.Cast<byte, float>(file.AsSpan(header.Length));
        for (int y = 0; y < height; y++)
        {
            int row = (height - 1 - y) * width;
            for (int x = 0; x < width; x++)
            {
                for (int c = 0; c < 3; c++)
                {
                    floats[(((y * width) + x) * 3) + c] = (float)halves[((row + x) * 4) + c] / exposure;
                }
            }
        }

        Result written = await files.WriteAsync(path, file, CancellationToken.None).ConfigureAwait(false);
        if (written.Ok)
            Terminal.WriteResult(path);
        else
            Log.Error($"The HDR screenshot could not be written: {written.Error}");
    }

    /// <summary>
    /// Writes what was read back to <paramref name="path"/> once the GPU is done with it, opaque as the window shows
    /// it, through the gem that writes textures.
    /// </summary>
    private async Task SaveAsync(GpuBuffer readback, string path, int width, int height, bool isBgra)
    {
        Result<ReadOnlyMemory<byte>> pixels = await gpu.ReadBackAsync(
                readback,
                0,
                width * height * 4,
                CancellationToken.None
            )
            .ConfigureAwait(false);
        if (!pixels.Ok)
        {
            Log.Error($"The screenshot could not be read back: {pixels.Error}");

            return;
        }

        byte[] rgba = pixels.Value.ToArray();
        for (int i = 0; i < rgba.Length; i += 4)
        {
            if (isBgra)
                (rgba[i], rgba[i + 2]) = (rgba[i + 2], rgba[i]);

            rgba[i + 3] = byte.MaxValue;
        }

        Texture picture = new()
        {
            Width = width,
            Height = height,
            Format = TextureFormat.Rgba8Srgb,
            Pixels = rgba,
            Levels = [new TextureLevel(width, height, 0, rgba.Length)],
            HasMipmaps = false,
            IsCompressed = false,
        };
        Result written = await assets
            .ExportAsync(picture, path, includesDefaults: false, null, CancellationToken.None)
            .ConfigureAwait(false);
        if (written.Ok)
            Terminal.WriteResult(path);
        else
            Log.Error($"The screenshot could not be written: {written.Error}");
    }
}
