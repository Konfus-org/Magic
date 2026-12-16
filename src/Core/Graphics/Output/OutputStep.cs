using System.Drawing;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using Magic.Debugging;
using Magic.Events;
using Magic.Files;
using Magic.Graphics.Api;
using Magic.Graphics.Graph;
using Magic.Graphics.Resources;
using Magic.Graphics.Steps;
using Magic.Graphics.Views;
using Magic.Graphics.Worlds;
using Magic.Media;
using Magic.Threading;
using Magic.Utils;

namespace Magic.Graphics.Output;

/// <summary>
/// Core's output: it shows each view's picture in its part of the window or its render texture, saves the screenshots
/// asked for, and draws the cover of a load and the failure banner over the window.
/// </summary>
/// <remarks>
/// It has three render steps: the start of the frame, after the world step, which fills the window with black; the
/// show, once for each view, which shows the picture that the rendering gems made of it, or its depth; and the end
/// of the frame, last. The window is filled with black before the views, so a part that no view draws is black.
/// <see cref="Ask"/> takes the screenshots that the game thread asks for. The steps run on the render thread.
/// </remarks>
internal sealed class OutputStep : Disposable, IRenderFrom<GpuWorld>, IRenderFrom<ShowInputs>, IRender
{
    /// <summary>
    /// The owner of the output's debug view, the first part of its key.
    /// </summary>
    private const string Owner = "Output";

    private readonly Assets _assets;

    private readonly GpuResources _gpu;

    private readonly IFileSystem _files;

    private readonly FailureBanner _banner;

    private readonly EventCoordinator _events;

    private readonly DebugView _fontView = new(
        Owner,
        "BannerFont",
        "The picture, with one line of the failure banner's font."
    );

    private readonly DebugView _depthView = new(Owner, "Depth", "The distance to the nearest surface.");

    private readonly ViewSettings _settings;

    /// <summary>
    /// The shaders that fill the window with one colour: black behind the views, and the cover of a load.
    /// </summary>
    private readonly DrawShaders _cover;

    /// <summary>
    /// The shaders that encode the picture of a view into its output.
    /// </summary>
    private readonly DrawShaders _output;

    private readonly List<string> _screenshots = [];

    /// <summary>
    /// The screenshots asked for on the game thread, which no frame may lose.
    /// </summary>
    private readonly Channel<string> _asked = Channel.CreateUnbounded<string>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = true }
    );

    /// <summary>
    /// What this frame shows in the window, in the order that it draws: each view's light, its output and its part of
    /// the window, for the screenshots. The light is the picture after a gem that resolves it, before the post effects:
    /// what the viewer sees. Without a gem that resolves it, it is the lit picture.
    /// </summary>
    private readonly List<(GpuTexture Light, GpuTexture Output, Rectangle Section)> _windowViews = [];

    /// <summary>
    /// The size of the picture that the sections of <see cref="_windowViews"/> are parts of.
    /// </summary>
    private Size _windowSize;

    /// <summary>
    /// What the light of each view of the window is multiplied by, which an HDR screenshot takes out again.
    /// </summary>
    private float _exposure;

    private float _coverOpacity;

    private GpuTexture _window;

    /// <summary>
    /// The light that lights the world in this frame, as Core's world step picked it, for the colour of the cover.
    /// </summary>
    private Sun? _sun;

    private bool _hasShown;

    public OutputStep(
        Assets assets,
        GpuResources gpu,
        IFileSystem files,
        EventCoordinator events,
        DebugViews debugViews,
        ViewSettings settings
    )
    {
        _assets = assets;
        _gpu = gpu;
        _files = files;
        _events = events;
        _settings = settings;
        _cover = DrawShaders.CreateFullscreen(assets, "Core/Output", "DrawCoverPixel");
        _output = DrawShaders.CreateFullscreen(assets, "Core/Output", "EncodeOutputPixel");
        _banner = new FailureBanner(assets, gpu);
        Track(_banner);
        Track(debugViews.Register(_fontView));
        Track(debugViews.Register(_depthView));
    }

    /// <summary>
    /// Takes the screenshots that this frame's events ask for. Game thread.
    /// </summary>
    public void Ask(in Projects.Frame frame)
    {
        foreach (ScreenshotRequested asked in frame.Events.Get<ScreenshotRequested>())
        {
            _asked.Writer.TryWrite(asked.Path);
        }
    }

    /// <summary>
    /// The start of the frame: takes the screenshots and the cover, and fills the window with black.
    /// </summary>
    public void Render(in RenderFrame frame, RenderGraph graph, in GpuWorld world)
    {
        _sun = world.Sun;
        while (_asked.Reader.TryRead(out string? path))
        {
            _screenshots.Add(path);
        }

        _coverOpacity = world.Frame.CoverOpacity;
        _windowViews.Clear();
        _window = _gpu.WindowTarget;
        if (_window.IsNone)
            return;

        FillBlack(frame, graph, _window, RenderStage.Prepare);
    }

    /// <summary>
    /// The show: what the view shows, into its render texture, or into its output texture and from there into its part
    /// of the window. It shows the display picture when a gem made one, else the picture in HDR, clamped. The debug
    /// view of the depth shows the view's depth.
    /// </summary>
    public void Render(in RenderFrame frame, RenderGraph graph, in ShowInputs input)
    {
        RenderView view = input.View;
        // The gem that asked for a capture view takes its picture: nothing shows it.
        if (view.CaptureOf is not null)
            return;

        // The light of the picture before the post effects, which an HDR screenshot saves.
        GpuTexture light = input.Picture.Hdr;
        (GpuTexture picture, OutputMode mode) = input.Picture switch
        {
            _ when frame.DebugView == _depthView => (view.Depth, OutputMode.Depth),
            { Display: { } display } => (display, input.Picture.Mode),
            _ => (light, OutputMode.Clamped),
        };
        GpuTexture into = view.RenderTexture;
        if (into.IsNone)
        {
            into = _gpu.GetTexture(
                frame,
                new TextureDescription(
                    "Output",
                    view.OutputSize.Width,
                    view.OutputSize.Height,
                    GpuFormat.R8G8B8A8Srgb,
                    TextureUsages.ColorTarget | TextureUsages.Sampled | TextureUsages.CopySource
                )
            );
        }

        OutputConstants row = new()
        {
            Source = picture.Id,
            Sampler = _gpu.GetSampler(frame, Samplers.TrilinearClamp).Id,
            Mode = (uint)mode,
            Near = view.Matrices.Near,
            DepthFar = _settings.DepthViewFar,
        };
        GpuBuffer constants = _gpu.GetConstants(frame, "Output constants", row);
        if (frame.LacksResource)
            return;

        graph
            .Draw(
                "Output",
                _output,
                new GpuRenderTargets { Colors = [new GpuTarget { Texture = into, Load = TargetLoad.Discard }] },
                new GpuConstants(constants.Id),
                RenderStage.Output
            )
            .Reads(picture, constants)
            .DrawTriangle(new Rectangle(Point.Empty, view.OutputSize));
        if (view.RenderTexture.IsNone)
        {
            _windowViews.Add((light, into, view.Section));
            _windowSize = input.Views.Window;
            _exposure = view.Exposure;
            if (!_window.IsNone)
                graph.Blit(into, _window, view.Section, RenderStage.Output);
        }

        // The console's wait holds until the first view is shown.
        if (!_hasShown)
        {
            _hasShown = true;
            _events.Publish(new FirstFrameDrawn());
        }
    }

    /// <summary>
    /// The half floats of <paramref name="pixels"/> as a PFM: its header, then each row's red, green and blue as
    /// 32-bit floats, from the bottom row up.
    /// </summary>
    private static byte[] ToPfm(ReadOnlyMemory<byte> pixels, int width, int height, float exposure)
    {
        byte[] header = System.Text.Encoding.ASCII.GetBytes($"PF\n{width} {height}\n-1.0\n");
        byte[] file = new byte[header.Length + (width * height * 12)];
        header.CopyTo(file, 0);
        ReadOnlySpan<Half> halves = MemoryMarshal.Cast<byte, Half>(pixels.Span);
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

        return file;
    }

    /// <summary>
    /// The texels of <paramref name="pixels"/> as an opaque RGBA texture.
    /// </summary>
    private static Texture ToTexture(ReadOnlyMemory<byte> pixels, TextureDescription shot)
    {
        bool isBgra = shot.Format is GpuFormat.B8G8R8A8Srgb or GpuFormat.B8G8R8A8Unorm;
        byte[] rgba = pixels.ToArray();
        for (int i = 0; i < rgba.Length; i += 4)
        {
            if (isBgra)
                (rgba[i], rgba[i + 2]) = (rgba[i + 2], rgba[i]);

            rgba[i + 3] = byte.MaxValue;
        }

        return new Texture
        {
            Width = shot.Width,
            Height = shot.Height,
            Format = TextureFormat.Rgba8Srgb,
            Pixels = rgba,
            Levels = [new TextureLevel(shot.Width, shot.Height, 0, rgba.Length)],
            HasMipmaps = false,
            IsCompressed = false,
        };
    }

    /// <summary>
    /// The end of the frame: the screenshots, the cover of a load and the frame's failures, over the window.
    /// </summary>
    void IRender.Render(in RenderFrame frame, RenderGraph graph)
    {
        SaveScreenshots(frame, graph);

        // The pictures of this frame may be transient textures, which no later frame can read, also when a later
        // frame does not prepare.
        _windowViews.Clear();
        if (!_window.IsNone && _coverOpacity > 0)
        {
            // The cover is an off-white while the light that lights the world is a sun or a light alone above the
            // horizon, and black under a moon or at night.
            bool isDay =
                _sun is not { } light
                || (light.Mode != Ecs.Components.DirectionalLightMode.Moon && light.Illuminance != Vector3.Zero);
            Vector3 color = isDay ? new Vector3(0.93f, 0.92f, 0.9f) : Vector3.Zero;
            GpuBuffer cover = _gpu.GetConstants(frame, "Cover", new Vector4(color * _coverOpacity, _coverOpacity));
            TextureDescription window = _gpu.GetDescription(_window);
            if (!frame.LacksResource)
            {
                graph
                    .Draw(
                        "Cover",
                        _cover with
                        {
                            Blend = BlendMode.Alpha,
                        },
                        new GpuRenderTargets { Colors = [new GpuTarget { Texture = _window }] },
                        new GpuConstants(cover.Id),
                        RenderStage.Cover
                    )
                    .Reads(cover)
                    .DrawTriangle(new Rectangle(0, 0, window.Width, window.Height));
            }
        }

        _banner.Record(graph, frame, frame.DebugView == _fontView);
    }

    /// <summary>
    /// Copies the window for each screenshot asked for, and writes it once the GPU is done. An HDR screenshot, and one
    /// without a window, puts the views of the window together itself. A screenshot that the frame cannot take goes
    /// behind the others, so a later frame tries it again and it holds none of them up.
    /// </summary>
    private void SaveScreenshots(in RenderFrame frame, RenderGraph graph)
    {
        if (_screenshots.Count == 0)
            return;

        string path = _screenshots[0];
        _screenshots.RemoveAt(0);
        bool isHdr = path.EndsWith(".pfm", StringComparison.OrdinalIgnoreCase);
        GpuTexture shot = isHdr || _window.IsNone ? ComposeWindow(frame, graph, isHdr) : _window;
        if (shot.IsNone)
        {
            _screenshots.Add(path);

            return;
        }

        TextureDescription description = _gpu.GetDescription(shot);
        int texelBytes = isHdr ? 8 : 4;
        GpuBuffer readback = _gpu.GetBuffer(
            frame,
            new BufferDescription(
                isHdr ? "HDR screenshot" : "Screenshot",
                (long)description.Width * description.Height * texelBytes,
                BufferUsages.Readback
            )
        );
        if (frame.LacksResource)
        {
            _screenshots.Add(path);

            return;
        }

        graph.ReadBack(shot, readback, RenderStage.Cover);
        SaveAsync(readback, path, description, isHdr, _exposure).FireAndForget();
    }

    /// <summary>
    /// Fills <paramref name="texture"/> with black, so a part that no view draws is black. It is also cleared, for the
    /// frames in which the shaders are not built.
    /// </summary>
    private void FillBlack(in RenderFrame frame, RenderGraph graph, GpuTexture texture, RenderStage stage)
    {
        GpuBuffer black = _gpu.GetBuffer(frame, new BufferDescription("Window black", 16));

        // The colour never changes. A buffer that was made again has no colour yet.
        if (!_gpu.IsUploaded(black))
            _gpu.Upload(black, [new Vector4(0, 0, 0, 1)]);

        if (frame.LacksResource)
            return;

        TextureDescription size = _gpu.GetDescription(texture);
        graph
            .Draw(
                "Window black",
                _cover,
                new GpuRenderTargets { Colors = [new GpuTarget { Texture = texture, Load = TargetLoad.Clear }] },
                new GpuConstants(black.Id),
                stage
            )
            .Reads(black)
            .DrawTriangle(new Rectangle(0, 0, size.Width, size.Height));
    }

    /// <summary>
    /// Puts the light of each view of the window, or its output, in its part of one picture, as the window shows them.
    /// A part that no view draws is black.
    /// </summary>
    /// <returns>The picture, or none when no view draws into the window or it was not made.</returns>
    private GpuTexture ComposeWindow(in RenderFrame frame, RenderGraph graph, bool isHdr)
    {
        if (_windowViews.Count == 0)
            return GpuTexture.None;

        GpuTexture composed = _gpu.GetTransientTexture(
            frame,
            new TextureDescription(
                isHdr ? "HDR window" : "Composed window",
                _windowSize.Width,
                _windowSize.Height,
                isHdr ? GpuFormat.R16G16B16A16Sfloat : GpuFormat.R8G8B8A8Srgb,
                TextureUsages.ColorTarget | TextureUsages.CopySource | TextureUsages.CopyDestination
            )
        );
        if (frame.LacksResource)
            return GpuTexture.None;

        FillBlack(frame, graph, composed, RenderStage.Cover);
        if (frame.LacksResource)
            return GpuTexture.None;

        foreach ((GpuTexture light, GpuTexture output, Rectangle section) in _windowViews)
        {
            graph.Blit(isHdr ? light : output, composed, section, RenderStage.Cover);
        }

        return composed;
    }

    /// <summary>
    /// Writes what was read back to <paramref name="path"/> once the GPU is done with it. An HDR screenshot is a PFM
    /// of the light before the exposure. Another is the picture, opaque as the window shows it, through the gem that
    /// writes textures.
    /// </summary>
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
            Log.Error($"The screenshot could not be read back: {pixels.Error}");

            return;
        }

        Result written = isHdr
            ? await _files
                .WriteAsync(path, ToPfm(pixels.Value, shot.Width, shot.Height, exposure), CancellationToken.None)
                .ConfigureAwait(false)
            : await _assets
                .ExportAsync(ToTexture(pixels.Value, shot), path, includesDefaults: false, null, CancellationToken.None)
                .ConfigureAwait(false);
        if (written.Ok)
            Terminal.WriteResult(path);
        else
            Log.Error($"The screenshot could not be written: {written.Error}");
    }
}

/// <summary>
/// What the output's show takes for one view: the frame's views, the view and its picture.
/// </summary>
internal readonly record struct ShowInputs(RenderViews Views, RenderView View, Picture Picture);
