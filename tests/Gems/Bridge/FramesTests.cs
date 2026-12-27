using System.Drawing;
using System.IO;
using Magic.Graphics.Api;
using Magic.Graphics.Graph;
using Magic.Graphics.Views;
using Magic.Testing;
using Magic.Utils;
using Xunit;
using Log = Magic.Debugging.Log;

namespace Magic.Bridge.Tests;

/// <summary>
/// The pictures of the window that reach the owner. Its pipe is a stream in memory that is connected already.
/// </summary>
public sealed class FramesTests
{
    // A picture of 2 by 1 pixels, and the message that holds it.
    private static ReadOnlySpan<byte> Pixels => [10, 20, 30, 40, 50, 60, 70, 80];

    private static ReadOnlySpan<byte> Message => [2, 0, 0, 0, 1, 0, 0, 0, 10, 20, 30, 40, 50, 60, 70, 80];

    [Fact]
    public void AFrameReachesTheOwnerAsItsSizeAndThenItsPixels()
    {
        using MemoryStream pipe = new();
        using TestRun run = CreateRun(CreateOwner(pipe));
        using Frames frames = CreateFrames(run);

        frames.SendFrame(TestGpu.CreateFrame(0), CreateGraph(), new FrameInput(CreateView(), default));

        Assert.Equal(Message, pipe.ToArray());
    }

    [Fact]
    public void OnlyTheFirstViewOfAFrameIsSent()
    {
        using MemoryStream pipe = new();
        using TestRun run = CreateRun(CreateOwner(pipe));
        using Frames frames = CreateFrames(run);
        RenderGraph graph = CreateGraph();
        frames.SendFrame(TestGpu.CreateFrame(0), graph, new FrameInput(CreateView(), default));

        frames.SendFrame(TestGpu.CreateFrame(0), graph, new FrameInput(CreateView() with { Index = 1 }, default));

        Assert.Equal(Message, pipe.ToArray());
    }

    [Fact]
    public void ACaptureViewIsNotSent()
    {
        using MemoryStream pipe = new();
        using TestRun run = CreateRun(CreateOwner(pipe));
        using Frames frames = CreateFrames(run);
        RenderView capture = CreateView() with { CaptureOf = 0 };

        frames.SendFrame(TestGpu.CreateFrame(0), CreateGraph(), new FrameInput(capture, default));

        Assert.Empty(pipe.ToArray());
    }

    [Fact]
    public void AViewIntoARenderTextureIsNotSent()
    {
        using MemoryStream pipe = new();
        using TestRun run = CreateRun(CreateOwner(pipe));
        using Frames frames = CreateFrames(run);
        RenderView mirror = CreateView() with { RenderTexture = new GpuTexture(7) };

        frames.SendFrame(TestGpu.CreateFrame(0), CreateGraph(), new FrameInput(mirror, default));

        Assert.Empty(pipe.ToArray());
    }

    [Theory]
    [InlineData(false, false, "frames")]
    [InlineData(true, true, "frames")]
    [InlineData(true, false, null)]
    public void AnOwnerThatTakesNoFramesGetsNone(bool isReady, bool isStopping, string? pipeName)
    {
        using MemoryStream pipe = new();
        AppOwner owner = CreateOwner(pipe);
        owner.IsReady = isReady;
        owner.IsStopping = isStopping;
        owner.FramePipe = pipeName;
        using TestRun run = CreateRun(owner);
        using Frames frames = CreateFrames(run);

        frames.SendFrame(TestGpu.CreateFrame(0), CreateGraph(), new FrameInput(CreateView(), default));

        Assert.Empty(pipe.ToArray());
    }

    [Fact]
    public async Task AFrameIsSkippedWhileTheOneBeforeItIsOnItsWay()
    {
        using MemoryStream pipe = new();
        AppOwner owner = CreateOwner(pipe);
        using TestRun run = CreateRun(owner);
        using Frames frames = CreateFrames(run);
        TaskCompletionSource<Result<ReadOnlyMemory<byte>>> drawn = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        RenderGraph graph = TestGpu.CreateGraph(new FakeGraphicsApi { ReadBack = drawn.Task });
        frames.SendFrame(TestGpu.CreateFrame(0), graph, new FrameInput(CreateView(), default));

        frames.SendFrame(TestGpu.CreateFrame(1, index: 1), graph, new FrameInput(CreateView(), default));
        drawn.SetResult(Result.Success<ReadOnlyMemory<byte>>(Pixels.ToArray()));
        await owner.FrameSent.ConfigureAwait(true);

        Assert.Equal(Message, pipe.ToArray());
    }

    [Fact]
    public void APipeThatTheOwnerClosedIsLetGoForANewConnection()
    {
        AppOwner owner = CreateOwner(new Closed());
        using TestRun run = CreateRun(owner);
        using Frames frames = CreateFrames(run);

        frames.SendFrame(TestGpu.CreateFrame(0), CreateGraph(), new FrameInput(CreateView(), default));

        Assert.Null(owner.Frames);
    }

    [Fact]
    public void AFrameThatTheGpuDoesNotGiveBackWarnsWithTheReason()
    {
        using MemoryStream pipe = new();
        using TestRun run = CreateRun(CreateOwner(pipe));
        using Frames frames = CreateFrames(run);
        Lines lines = new();
        using Subscription sink = run.Get<Log>().Register(lines);
        RenderGraph graph = TestGpu.CreateGraph(
            new FakeGraphicsApi
            {
                ReadBack = Task.FromResult<Result<ReadOnlyMemory<byte>>>(Result.Failure("the device is lost")),
            }
        );

        frames.SendFrame(TestGpu.CreateFrame(0), graph, new FrameInput(CreateView(), default));

        Assert.Contains(lines.Messages, line => line.Contains("the device is lost", StringComparison.Ordinal));
    }

    // An owner that takes frames, connected to the pipe.
    // The owner of each test has its pipe, so the gem connects none.
    private static Frames CreateFrames(TestRun run) =>
        new(
            run.Get<App>(),
            static (name, _) => Task.FromException<Stream>(new IOException($"No pipe is named {name}.")),
            run.Get<Log>()
        );

    private static AppOwner CreateOwner(Stream pipe) =>
        new("Editor")
        {
            IsReady = true,
            FramePipe = "frames",
            Frames = pipe,
        };

    private static TestRun CreateRun(AppOwner owner)
    {
        TestRun run = new();
        run.SetOwner(owner);

        return run;
    }

    // A graph whose GPU gives the pixels for each readback.
    private static RenderGraph CreateGraph() =>
        TestGpu.CreateGraph(
            new FakeGraphicsApi { ReadBack = Task.FromResult(Result.Success<ReadOnlyMemory<byte>>(Pixels.ToArray())) }
        );

    // The view of a window of 2 by 1 pixels.
    private static RenderView CreateView() =>
        new()
        {
            Index = 0,
            Size = new Size(2, 1),
            OutputSize = new Size(2, 1),
            Row = default,
            Depth = default,
            Matrices = default,
            Exposure = 1,
            FrameIndex = 0,
            RenderTexture = default,
            Section = default,
        };

    // The pipe of an owner that closed it.
    private sealed class Closed : MemoryStream
    {
        public override ValueTask WriteAsync(
            ReadOnlyMemory<byte> buffer,
            CancellationToken cancellationToken = default
        ) => throw new IOException("The pipe is closed.");
    }
}
