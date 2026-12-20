using System.Buffers.Binary;
using System.Drawing;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using Magic.Debugging;
using Magic.Graphics.Api;
using Magic.Graphics.Gpu;
using Magic.Graphics.Graph;
using Magic.Graphics.Output;
using Magic.Graphics.Steps;
using Magic.Graphics.Views;
using Magic.Media;
using Magic.Threading;
using Magic.Utils;

namespace Magic.Bridge;

/// <summary>
/// The twin of <c>BridgeConstants</c> in <c>Bridge/Bridge.slang</c>: the picture that the copy samples.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct BridgeConstants
{
    public GpuTexture Source;
    public GpuSampler Sampler;
    public uint Pad0;
    public uint Pad1;
}

/// <summary>
/// What the frame stream takes for each view: the view, and its newest picture.
/// </summary>
public readonly record struct BridgeInput(RenderView View, Picture Picture);

/// <summary>
/// Sends the finished picture of one camera target to the owner of Magic, over a WebSocket to <c>/magic/frames</c> on
/// <see cref="AppOwner.Port"/>. A message is the width and the height as two little-endian 32-bit integers, then the
/// pixels: RGBA, 8 bits a channel in sRGB, opaque, top row first. The gem's shader draws the picture into an 8-bit
/// copy, which the gem reads back.
/// </summary>
/// <remarks>
/// It sends one view a frame: the first view of the target. While a frame is on its way, the stream skips the frames
/// that come after it. If Magic has no owner, the stream sends nothing.
/// </remarks>
public sealed class Renderer(BridgeSettings settings, App app, Assets assets) : IRenderFrom<BridgeInput>, IDisposable
{
    /// <summary>
    /// The width and the height before the pixels of a message.
    /// </summary>
    private const int HeaderBytes = 8;

    /// <summary>
    /// How long the stream waits between two tries to connect to the owner, in milliseconds.
    /// </summary>
    private const long RetryMilliseconds = 1000;

    private readonly CancellationTokenSource _stopping = new();

    /// <summary>
    /// The shaders that draw the picture into the 8-bit copy.
    /// </summary>
    private readonly DrawShaders _encode = DrawShaders.CreateFullscreen(assets, "Bridge/Bridge", "EncodeBridgePixel");

    /// <summary>
    /// The connection to the owner, or null before it is made. A task sets it, the render thread reads it.
    /// </summary>
    private ClientWebSocket? _owner;

    /// <summary>
    /// 1 while a task connects to the owner, else 0.
    /// </summary>
    private int _isConnecting;

    /// <summary>
    /// When the stream can next try to connect, as <see cref="Environment.TickCount64"/>.
    /// </summary>
    private long _nextTry;

    /// <summary>
    /// 1 while a frame is on its way to the owner, else 0.
    /// </summary>
    private int _isSending;

    private bool _hasReadTarget;

    /// <summary>
    /// The render texture to send, or none for the window.
    /// </summary>
    private AssetHandle<RenderTexture> _target;

    /// <summary>
    /// The frame that the stream last took a view of, so it takes one view a frame.
    /// </summary>
    private uint? _lastFrame;

    /// <summary>
    /// The message that <see cref="SendAsync"/> fills and sends. Only one send uses it at a time.
    /// </summary>
    private byte[] _message = [];

    public void Dispose()
    {
        _stopping.Cancel();
        Interlocked.Exchange(ref _owner, null)?.Dispose();
        _stopping.Dispose();
    }

    public void Render(in RenderFrame frame, RenderGraph graph, in BridgeInput input)
    {
        if (app.Owner is not { } owner)
            return;

        // The target is found one time, at the first frame. Brain teaser 1 finds it again when it changes.
        if (!_hasReadTarget)
        {
            _hasReadTarget = true;
            if (settings.StreamTarget?.Length > 0)
            {
                _target = assets.Find<RenderTexture>(settings.StreamTarget);
                if (_target == AssetHandle<RenderTexture>.None)
                    Log.Error(
                        $"Bridge.StreamTarget {settings.StreamTarget} is no render texture, so no frames are sent."
                    );
            }
        }

        if (settings.StreamTarget?.Length > 0 && _target == AssetHandle<RenderTexture>.None)
            return;

        // A capture view, such as a face of a reflection probe, is not seen. The window can have more than one view,
        // for example in a split screen. The stream takes the first.
        RenderView view = input.View;
        if (view.CaptureOf is not null || view.Target != _target || _lastFrame == frame.Index)
            return;

        _lastFrame = frame.Index;
        if (Volatile.Read(ref _owner) is not { State: WebSocketState.Open } link)
        {
            Connect(owner.Port);

            return;
        }

        if (!graph.IsReady(frame, _encode.Vertex, _encode.Pixel))
            return;

        // The picture for the display when a gem made one, else the picture in HDR, which the copy clamps.
        GpuTexture picture = input.Picture.Display ?? input.Picture.Hdr;

        // The copy, the readback buffer and the constants are asked for in each frame that has a link, also while a
        // frame is on its way, so Core keeps them.
        Size size = view.OutputSize;
        GpuTexture copy = graph.GetTexture(
            frame,
            new TextureDescription(
                BridgeResources.Copy,
                size.Width,
                size.Height,
                GpuFormat.R8G8B8A8Srgb,
                TextureUsages.ColorTarget | TextureUsages.CopySource
            )
        );
        GpuBuffer readback = graph.GetBuffer(
            frame,
            new BufferDescription(BridgeResources.Readback, (long)size.Width * size.Height * 4, BufferUsages.Readback)
        );
        GpuBuffer constants = graph.GetConstants(
            frame,
            BridgeResources.Constants,
            new BridgeConstants { Source = picture, Sampler = graph.GetSampler(frame, Samplers.TrilinearClamp) }
        );
        if (frame.LacksResource || Interlocked.CompareExchange(ref _isSending, 1, 0) != 0)
            return;

        graph
            .Draw(
                "Bridge copy",
                _encode,
                new GpuRenderTargets { Colors = [new GpuTarget { Texture = copy, Load = TargetLoad.Discard }] },
                new GpuConstants(constants.Id),
                RenderStage.Cover
            )
            .Reads(picture, constants)
            .DrawTriangle(new Rectangle(Point.Empty, size));
        graph.ReadBack(copy, readback, RenderStage.Cover);
        SendAsync(graph, link, readback, size).FireAndForget();
    }

    /// <summary>
    /// Starts a connection to the owner, if no connection starts now and the last try was long enough ago.
    /// </summary>
    private void Connect(int port)
    {
        long now = Environment.TickCount64;
        if (now < _nextTry || Interlocked.CompareExchange(ref _isConnecting, 1, 0) != 0)
            return;

        _nextTry = now + RetryMilliseconds;
        ConnectAsync(port, _stopping.Token).FireAndForget();
    }

    private async Task ConnectAsync(int port, CancellationToken stopping)
    {
        ClientWebSocket? link = new();
        try
        {
            await link.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/magic/frames"), stopping).ConfigureAwait(false);
            Interlocked.Exchange(ref _owner, link)?.Dispose();
            link = null;
        }
        catch (WebSocketException)
        {
            // The owner does not take frames now. The stream tries again at a later frame.
        }
        catch (OperationCanceledException)
        {
            // The gem is disposed.
        }
        finally
        {
            link?.Dispose();
            Volatile.Write(ref _isConnecting, 0);
        }
    }

    /// <summary>
    /// Sends the frame in <paramref name="readback"/> to <paramref name="link"/> once the GPU has drawn it. Call it in
    /// the same frame as the readback.
    /// </summary>
    private async Task SendAsync(RenderGraph graph, WebSocket link, GpuBuffer readback, Size size)
    {
        // The token is taken now, as the run can end and dispose its source while the frame is on its way.
        CancellationToken stopping = _stopping.Token;
        try
        {
            int pixelBytes = size.Width * size.Height * 4;
            Result<ReadOnlyMemory<byte>> pixels = await graph
                .ReadBackAsync(readback, 0, pixelBytes, stopping)
                .ConfigureAwait(false);
            if (!pixels.Ok)
            {
                Log.Warn($"The frame could not be read back: {pixels.Error}");

                return;
            }

            if (_message.Length != HeaderBytes + pixelBytes)
                _message = new byte[HeaderBytes + pixelBytes];

            BinaryPrimitives.WriteInt32LittleEndian(_message, size.Width);
            BinaryPrimitives.WriteInt32LittleEndian(_message.AsSpan(4), size.Height);
            pixels.Value.Span.CopyTo(_message.AsSpan(HeaderBytes));

            await link.SendAsync(_message, WebSocketMessageType.Binary, true, stopping).ConfigureAwait(false);
        }
        catch (WebSocketException)
        {
            // The owner closed the connection. The stream connects again at a later frame.
        }
        catch (OperationCanceledException)
        {
            // The gem is disposed.
        }
        finally
        {
            Volatile.Write(ref _isSending, 0);
        }
    }
}
