using System.Buffers.Binary;
using System.Drawing;
using System.IO;
using System.IO.Pipes;
using Magic.Debugging;
using Magic.Graphics.Api;
using Magic.Graphics.Graph;
using Magic.Graphics.Output;
using Magic.Graphics.Steps;
using Magic.Graphics.Views;
using Magic.Media;
using Magic.Threading;
using Magic.Utils;

namespace Magic.Bridge;

/// <summary>
/// What the frames take for each view: the view, and its newest picture.
/// </summary>
internal readonly record struct FrameInput(RenderView View, Picture Picture);

/// <summary>
/// Sends the picture of the window to the owner on the pipe that it named, as protocol v1's <c>pixels</c> transport:
/// the width and the height as little-endian 32-bit integers, then the pixels in RGBA, 8 bits a channel in sRGB, top
/// row first.
/// </summary>
/// <remarks>
/// It sends the first view of the window in a frame. While a frame is on its way, it skips the frames after it, so
/// the render loop never waits for the owner.
/// </remarks>
internal sealed class Frames(App app) : Disposable
{
    private const int HeaderBytes = 8;

    private static readonly ResourceHandle<GpuTexture> _copyHandle = new("Bridge frame");
    private static readonly ResourceHandle<GpuBuffer> _readbackHandle = new("Bridge readback");

    private readonly CancellationTokenSource _stopping = new();
    private uint? _lastFrame;
    private byte[] _message = [];

    public void SendFrame(in RenderFrame frame, RenderGraph graph, in FrameInput input)
    {
        // A capture view, such as a face of a probe, or a view into a render texture, is not the window.
        RenderView view = input.View;
        if (
            app.Owner is not { IsReady: true, IsStopping: false, FramePipe: { } name } owner
            || view.CaptureOf is not null
            || !view.RenderTexture.IsNone
        )
        {
            return;
        }

        if (_lastFrame == frame.Index)
            return;

        _lastFrame = frame.Index;
        Size size = view.OutputSize;
        GpuTexture copy = graph.GetTexture(
            frame,
            new TextureDescription(
                _copyHandle,
                size.Width,
                size.Height,
                GpuFormat.R8G8B8A8Srgb,
                TextureUsages.ColorTarget | TextureUsages.CopySource | TextureUsages.CopyDestination
            )
        );
        GpuBuffer readback = graph.GetBuffer(
            frame,
            new BufferDescription(_readbackHandle, (long)size.Width * size.Height * 4, BufferUsages.Readback)
        );
        if (frame.LacksResource || !owner.FrameSent.IsCompleted)
            return;

        // The picture for the display when a gem made one, else the light, which the 8-bit copy clamps.
        GpuTexture picture = input.Picture.Display ?? input.Picture.Hdr;
        graph.Blit(picture, copy, new Rectangle(Point.Empty, size), TextureFilter.Linear, RenderStage.Cover);
        graph.ReadBack(copy, readback, RenderStage.Cover);
        owner.FrameSent = SendAsync(graph, owner, name, readback, size);
        owner.FrameSent.FireAndForget(ProcessLog.One);
    }

    protected override void OnDispose()
    {
        // The pipe stays open for the next run's frames.
        _stopping.Cancel();
        _stopping.Dispose();
    }

    // Sends the frame once the GPU has drawn it, and connects to the pipe first when it is not yet connected.
    private async Task SendAsync(RenderGraph graph, AppOwner owner, string name, GpuBuffer readback, Size size)
    {
        CancellationToken stopping = _stopping.Token;
        try
        {
            int pixelBytes = size.Width * size.Height * 4;
            Result<ReadOnlyMemory<byte>> pixels = await graph
                .ReadBackAsync(readback, 0, pixelBytes, stopping)
                .ConfigureAwait(false);
            if (!pixels.Ok)
            {
                ProcessLog.One.Warn($"A frame for the owner could not be read back: {pixels.Error}");

                return;
            }

            if (owner.Frames is not { } pipe)
            {
                NamedPipeClientStream made = new(".", name, PipeDirection.Out, PipeOptions.Asynchronous);
                await made.ConnectAsync(stopping).ConfigureAwait(false);
                owner.Frames = pipe = made;
            }

            if (_message.Length != HeaderBytes + pixelBytes)
                _message = new byte[HeaderBytes + pixelBytes];

            BinaryPrimitives.WriteInt32LittleEndian(_message, size.Width);
            BinaryPrimitives.WriteInt32LittleEndian(_message.AsSpan(4), size.Height);
            pixels.Value.Span.CopyTo(_message.AsSpan(HeaderBytes));

            // A write that started is not stopped: a part of a frame would put the owner's reads out of step.
            await pipe.WriteAsync(_message).ConfigureAwait(false);
        }
        catch (IOException ex)
        {
            // The owner closed the pipe. The next frame connects again.
            ProcessLog.One.Verbose($"A frame did not reach {owner.Name} on the pipe {name}: {ex.Message}");
            if (owner.Frames is { } closed)
                await closed.DisposeAsync().ConfigureAwait(false);
            owner.Frames = null;
        }
    }
}
