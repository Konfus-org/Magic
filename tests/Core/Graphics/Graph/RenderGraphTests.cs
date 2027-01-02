using System.Drawing;
using System.Linq;
using System.Numerics;
using Magic.Graphics.Api;
using Magic.Graphics.Features;
using Magic.Graphics.Graph;
using Magic.Media;
using Magic.Testing;
using Magic.Utils;
using Xunit;

namespace Magic.Tests.Graphics.Graph;

/// <summary>
/// The passes of a frame in the order that they run, and what a feature gets from the GPU for them.
/// </summary>
public sealed class RenderGraphTests
{
    private const StringComparison Ordinal = StringComparison.Ordinal;

    private static readonly RenderStage _early = new(10);

    private static readonly RenderStage _late = new(20);

    private static readonly Size _viewSize = new(8, 8);

    private static readonly ImageKey _light = CreateImage("Light");

    private static readonly BufferDescription _rows = new(new ResourceHandle<GpuBuffer>("Rows"), 64);

    [Fact]
    public void APassHasItsName()
    {
        using RenderTestRun run = new();

        AddPass(run, "Fill", _early, run.CreateBuffer("Rows"));

        Assert.Equal("Fill", Assert.Single(run.Present()).Name);
    }

    [Fact]
    public void APassHasItsConstants()
    {
        using RenderTestRun run = new();

        AddPass(run, "Fill", _early, run.CreateBuffer("Rows"));

        Assert.Equal(new GpuConstants(1, 2), Assert.Single(run.Present()).Constants);
    }

    [Fact]
    public void ThePassesRunByTheirStage()
    {
        using RenderTestRun run = new();
        GpuBuffer rows = run.CreateBuffer("Rows");
        AddPass(run, "Late", _late, rows);

        AddPass(run, "Early", _early, rows);

        Assert.Equal(["Early", "Late"], run.Present().GetNames());
    }

    [Fact]
    public void ThePassesOfAStageThatWriteOneResourceKeepTheirOrder()
    {
        using RenderTestRun run = new();
        GpuBuffer rows = run.CreateBuffer("Rows");
        AddPass(run, "First", _early, rows);

        AddPass(run, "Second", _early, rows);

        Assert.Equal(["First", "Second"], run.Present().GetNames());
    }

    [Fact]
    public void APassThatDidNotEndIsLeftOutWithAnError()
    {
        using RenderTestRun run = new();
        run.Graph.Compute("Open", TestGpu.CreateEntry("Open"), default, _early);

        AddPass(run, "Fill", _early, run.CreateBuffer("Rows"));

        Assert.Equal(["Fill"], run.Present().GetNames());
        Assert.Contains(run.Lines, static line => line.Contains("Open was never ended", StringComparison.Ordinal));
    }

    [Fact]
    public void AFrameDoesNotRunThePassesOfTheOneBefore()
    {
        using RenderTestRun run = new();
        AddPass(run, "Fill", _early, run.CreateBuffer("Rows"));
        run.Present();

        IReadOnlyList<GpuPass> passes = run.Present();

        Assert.Empty(passes);
    }

    [Fact]
    public void AFailedShaderFailsTheFrame()
    {
        using RenderTestRun run = new();
        run.Api.ShaderStates["Fill"] = GpuState.Failed;
        RenderFrame frame = run.BeginFrame();

        bool isReady = run.Graph.IsReady(frame, TestGpu.CreateEntry("Fill"));

        Assert.False(isReady);
        Assert.Equal(RenderFailureKind.Shader, Assert.Single(frame.Failures.ToArray()).Kind);
    }

    [Fact]
    public void AShaderThatBuildsDoesNotFailTheFrame()
    {
        using RenderTestRun run = new();
        run.Api.ShaderStates["Fill"] = GpuState.Loading;
        RenderFrame frame = run.BeginFrame();

        bool isReady = run.Graph.IsReady(frame, TestGpu.CreateEntry("Fill"));

        Assert.False(isReady);
        Assert.True(frame.Failures.IsEmpty);
    }

    [Theory]
    [InlineData(GpuState.Ready, GpuState.Loading, GpuState.Loading)]
    [InlineData(GpuState.Loading, GpuState.Failed, GpuState.Failed)]
    [InlineData(GpuState.Failed, GpuState.Ready, GpuState.Failed)]
    public void TheStateOfShadersIsTheWorstOfThem(GpuState first, GpuState second, GpuState state)
    {
        using RenderTestRun run = new();
        run.Api.ShaderStates["First"] = first;
        run.Api.ShaderStates["Second"] = second;

        GpuState made = run.Graph.GetState(TestGpu.CreateEntry("First"), TestGpu.CreateEntry("Second"));

        Assert.Equal(state, made);
    }

    [Fact]
    public void AFullGpuFailsTheFrameWithNoTexture()
    {
        using RenderTestRun run = new();
        RenderFrame frame = run.BeginFrame();
        run.Api.IsFull = true;

        GpuTexture texture = run.Graph.GetTexture(frame, CreateDescription("Lit", 8));

        Assert.True(texture.IsNone);
        Assert.True(frame.LacksResource);
        Assert.Equal(RenderFailureKind.Resource, Assert.Single(frame.Failures.ToArray()).Kind);
    }

    [Fact]
    public void EachViewKeepsATextureOfItsOwn()
    {
        using RenderTestRun run = new();
        RenderFrame frame = run.BeginFrame();
        TextureDescription description = CreateDescription("History", 8);
        GpuTexture first = run.Graph.GetKept(frame, description).Resource;

        GpuTexture second = run.Graph.GetKept(frame.ForView(1), description).Resource;

        Assert.NotEqual(first, second);
    }

    [Fact]
    public void AFlushMakesABufferThatAPassWroteOverItsUploadStale()
    {
        using RenderTestRun run = new();
        RenderFrame frame = run.BeginFrame();
        GpuBuffer rows = run.Graph.GetKept(frame, _rows).Resource;
        run.Graph.Upload<uint>(frame, rows, [1, 2]);
        AddPass(run, "Fill", _early, rows);
        run.Present();

        run.Flush();

        Assert.True(run.Graph.GetKept(run.BeginFrame(), _rows).IsStale);
    }

    [Fact]
    public void AFlushLeavesABufferThatOnlyAnUploadFilled()
    {
        using RenderTestRun run = new();
        RenderFrame frame = run.BeginFrame();
        run.Graph.Upload<uint>(frame, run.Graph.GetKept(frame, _rows).Resource, [1, 2]);
        run.Present();

        run.Flush();

        Assert.False(run.Graph.GetKept(run.BeginFrame(), _rows).IsStale);
    }

    [Fact]
    public void AFeatureReadsWhatTheRowsOfABufferName()
    {
        using RenderTestRun run = new();
        GpuBuffer rows = run.CreateBuffer("Rows");
        GpuBuffer written = run.CreateBuffer("Written");
        GpuTexture named = run.CreateTexture("Named", new(8, 8));

        run.Graph.Link(rows, named);
        run.Graph.Compute("Read", TestGpu.CreateEntry("Read"), default, _early).Reads(rows).Writes(written).Dispatch(1);

        Assert.True(Assert.Single(run.Present()).Reads(named));
    }

    [Fact]
    public void ABlitNamesThePart()
    {
        using RenderTestRun run = new();
        GpuTexture from = run.CreateTexture("From", new(8, 8));
        GpuTexture to = run.CreateTexture("To", new(8, 8));

        run.Graph.Blit(from, to, new Rectangle(1, 2, 3, 4), TextureFilter.Nearest, _early);

        GpuCommand blit = Assert.Single(run.Present()).LastCommand;
        Assert.Equal(((1ul << 32) | 2, (3ul << 32) | 4), (blit.Offset2, blit.Size));
    }

    [Fact]
    public void ABlitNamesItsTextures()
    {
        using RenderTestRun run = new();
        GpuTexture from = run.CreateTexture("From", new(8, 8));
        GpuTexture to = run.CreateTexture("To", new(8, 8));

        run.Graph.Blit(from, to, new Rectangle(1, 2, 3, 4), TextureFilter.Nearest, _early);

        GpuPass pass = Assert.Single(run.Present());
        Assert.Equal(
            (GpuCommandKind.BlitTexture, from.Id, to.Id),
            (pass.LastCommand.Kind, pass.LastCommand.Id, pass.LastCommand.Id2)
        );
        Assert.True(pass.Has(from, GpuAccess.CopySource) && pass.Has(to, GpuAccess.CopyDestination));
    }

    [Fact]
    public void ACopyNamesItsTextures()
    {
        using RenderTestRun run = new();
        GpuTexture from = run.CreateTexture("From", new(8, 8));
        GpuTexture to = run.CreateTexture("To", new(8, 8));

        run.Graph.Copy(from, to, _early);

        GpuCommand copy = Assert.Single(run.Present()).LastCommand;
        Assert.Equal((GpuCommandKind.CopyTexture, from.Id, to.Id), (copy.Kind, copy.Id, copy.Id2));
    }

    [Fact]
    public void ACopyOfABufferGoesToTheLevel()
    {
        using RenderTestRun run = new();
        GpuBuffer from = run.CreateBuffer("From");
        GpuTexture to = run.CreateTexture("To", new(8, 8));

        run.Graph.CopyBufferToTexture(from, 64, to, 2, _early);

        GpuCommand copy = Assert.Single(run.Present()).LastCommand;
        Assert.Equal(
            (GpuCommandKind.CopyBufferToTexture, from.Id, 64ul, to.Id, 2u),
            (copy.Kind, copy.Id, copy.Offset, copy.Id2, copy.X)
        );
    }

    [Fact]
    public void TransfersThatDoNotTouchEachOtherShareAPass()
    {
        using RenderTestRun run = new();
        run.Graph.Clear(run.CreateBuffer("First"));

        run.Graph.Clear(run.CreateBuffer("Second"));

        Assert.Single(run.Present());
    }

    [Fact]
    public void ACopyFromWhatWasCopiedToRunsInAnotherPass()
    {
        using RenderTestRun run = new();
        GpuTexture first = run.CreateTexture("First", new(8, 8));
        GpuTexture second = run.CreateTexture("Second", new(8, 8));
        run.Graph.Copy(first, second, _early);

        run.Graph.Copy(second, first, _early);

        Assert.Equal([first.Id, second.Id], run.Present().Select(static pass => pass.LastCommand.Id));
    }

    [Fact]
    public void ATextureThatIsReadBackGoesToTheHost()
    {
        using RenderTestRun run = new();
        GpuTexture from = run.CreateTexture("From", new(8, 8));
        GpuBuffer to = run.CreateBuffer("To");

        run.Graph.ReadBack(from, to, _early);

        IReadOnlyList<GpuPass> passes = run.Present();
        Assert.Equal(
            (GpuCommandKind.CopyTextureToBuffer, from.Id, to.Id),
            (passes[0].LastCommand.Kind, passes[0].LastCommand.Id, passes[0].LastCommand.Id2)
        );
        Assert.True(passes[1].Has(to, GpuAccess.HostRead));
    }

    [Fact]
    public async Task ABufferThatIsReadBackGivesItsBytes()
    {
        using RenderTestRun run = new();
        run.Api.ReadBackBytes = new byte[] { 1, 2, 3 };

        Result<ReadOnlyMemory<byte>> read = await run.Graph.ReadBackAsync(
            run.CreateBuffer("Rows"),
            0,
            3,
            TestContext.Current.CancellationToken
        );

        Assert.Equal([1, 2, 3], read.Value.ToArray());
    }

    [Fact]
    public async Task ARunWithNoGpuReadsNothingBack()
    {
        using TestRun run = new();

        Result<ReadOnlyMemory<byte>> read = await run.Get<RenderGraph>()
            .ReadBackAsync(new GpuBuffer(1), 0, 3, TestContext.Current.CancellationToken);

        Assert.Equal("there is no GPU provider.", read.Error);
    }

    [Fact]
    public void UploadedRowsGoToTheirOffsetInTheBuffer()
    {
        using RenderTestRun run = new();
        GpuBuffer rows = run.CreateBuffer("Rows");

        run.Graph.Upload<uint>(run.BeginFrame(), rows, [7, 8], offset: 8);

        run.Present();
        Assert.Equal([0u, 0, 7, 8, 0], run.Api.GetRows<uint>(rows.Id)[..5]);
    }

    [Fact]
    public void RowsThatAFeatureWritesAfterItAskedForThemAreUploaded()
    {
        using RenderTestRun run = new();
        GpuBuffer rows = run.CreateBuffer("Rows");
        Span<uint> room = run.Graph.Upload<uint>(run.BeginFrame(), rows, 2);

        room[1] = 9;

        run.Present();
        Assert.Equal(9u, run.Api.GetRows<uint>(rows.Id)[1]);
    }

    [Fact]
    public void UploadedPixelsGoToTheirLevel()
    {
        using RenderTestRun run = new();
        GpuTexture texture = run.CreateTexture("Picture", new(2, 2));

        run.Graph.Upload(run.BeginFrame(), texture, [1, 2, 3, 4], level: 1);

        run.Present();
        Assert.Equal([1, 2, 3, 4], run.Api.GetPixels(texture, level: 1));
    }

    [Fact]
    public void RowsWithNoRoomInTheFrameAreNotSent()
    {
        using RenderTestRun run = new();
        run.Api.IsUploadFull = true;
        RenderFrame frame = run.BeginFrame();

        bool isSent = run.Graph.Upload<uint>(frame, run.CreateBuffer("Rows"), [7]);

        Assert.Equal((false, true), (isSent, frame.LacksResource));
        Assert.Empty(run.Present());
    }

    [Fact]
    public void AFeatureThatAsksForRowsWithNoRoomInTheFrameGetsNone()
    {
        using RenderTestRun run = new();
        run.Api.IsUploadFull = true;
        RenderFrame frame = run.BeginFrame();

        int count = run.Graph.Upload<uint>(frame, run.CreateBuffer("Rows"), 2).Length;

        Assert.Equal((0, true), (count, frame.LacksResource));
        Assert.Empty(run.Present());
    }

    [Fact]
    public void PixelsWithNoRoomInTheFrameAreNotSent()
    {
        using RenderTestRun run = new();
        run.Api.IsUploadFull = true;
        RenderFrame frame = run.BeginFrame();

        bool isSent = run.Graph.Upload(frame, run.CreateTexture("Picture", new(1, 1)), [1, 2, 3, 4]);

        Assert.Equal((false, true), (isSent, frame.LacksResource));
        Assert.Empty(run.Present());
    }

    [Fact]
    public void ARunWithNoGpuUploadsNothing()
    {
        using TestRun run = new();

        bool isSent = run.Get<RenderGraph>().Upload<uint>(TestGpu.CreateFrame(0), new GpuBuffer(1), [7]);

        Assert.False(isSent);
    }

    [Fact]
    public void ThePassThatRunsFirstOverwritesAnImage()
    {
        using RenderTestRun run = new();
        RenderFrame frame = run.BeginFrame();
        ImageRef late = run.Graph.Write(frame, _light, _viewSize);
        ImageRef early = run.Graph.Write(frame, _light, _viewSize);
        AddWrite(run, "Late", _late, late);
        AddWrite(run, "Early", _early, early);

        run.Present();

        ImageRow row = GetRow(run, late);
        Assert.Equal((early.Write, 1u << (int)late.Write), (row.FirstWrite, row.Earlier));
    }

    [Fact]
    public void APassThatIsLeftOutDoesNotOverwriteAnImage()
    {
        using RenderTestRun run = new();
        run.Api.LeftOut.Add("First");
        RenderFrame frame = run.BeginFrame();
        ImageRef first = run.Graph.Write(frame, _light, _viewSize);
        ImageRef second = run.Graph.Write(frame, _light, _viewSize);
        AddWrite(run, "First", _early, first);
        AddWrite(run, "Second", _late, second);

        run.Present();

        Assert.Equal(second.Write, GetRow(run, second).FirstWrite);
    }

    [Fact]
    public void AReadOfTheEarlierWritesDoesNotOverwriteAnImage()
    {
        using RenderTestRun run = new();
        RenderFrame frame = run.BeginFrame();
        ImageRef earlier = run.Graph.ReadEarlier(frame, _light, _viewSize);
        ImageRef written = run.Graph.Write(frame, _light, _viewSize);
        AddWrite(run, "Look", _early, earlier);
        AddWrite(run, "Write", _late, written);

        run.Present();

        Assert.Equal(written.Write, GetRow(run, written).FirstWrite);
    }

    [Fact]
    public void APassReadsTheTextureThatAnotherWrote()
    {
        using RenderTestRun run = new();
        RenderFrame frame = run.BeginFrame();
        ImageRef read = run.Graph.Read(frame, _light);
        AddRead(run, "Read", _late, read);
        AddWrite(run, "Write", _early, run.Graph.Write(frame, _light, _viewSize));

        IReadOnlyList<GpuPass> passes = run.Present();

        GpuPass reader = Assert.Single(passes, static pass => pass.Name == "Read");
        GpuTexture written = new(GetRow(run, read).Texture);
        Assert.Equal(8, run.Api.GetDescription(written).Width);
        Assert.True(reader.Reads(written));
    }

    [Fact]
    public void AnImageThatNoPassWritesIsItsDefault()
    {
        using RenderTestRun run = new();
        ImageRef read = run.Graph.Read(run.BeginFrame(), _light);
        AddRead(run, "Read", _late, read);

        run.Present();

        ImageRow row = GetRow(run, read);
        Assert.Equal((_light.Default, 0u), (row.Default, row.Texture));
    }

    [Fact]
    public void AnImageWithLayersIsAVolume()
    {
        using RenderTestRun run = new();
        ImageRef written = run.Graph.Write(run.BeginFrame(), _light with { LayerCount = 4 }, _viewSize);
        AddWrite(run, "Write", _early, written);

        run.Present();

        TextureDescription made = run.Api.GetDescription(new GpuTexture(GetRow(run, written).Texture));
        Assert.Equal((TextureKind.Texture3D, 4), (made.Kind, made.Depth));
    }

    [Fact]
    public void AReadBeforeTheWriteFailsTheFrame()
    {
        using RenderTestRun run = new();
        RenderFrame frame = run.BeginFrame();
        AddRead(run, "Read", _early, run.Graph.Read(frame, _light));
        AddWrite(run, "Write", _late, run.Graph.Write(frame, _light, _viewSize));

        run.Present();

        Assert.Contains(run.Lines, static line => line.Contains("Read reads Light, which a later pass", Ordinal));
    }

    [Fact]
    public void AnImageTakesNoMoreThan31Writes()
    {
        using RenderTestRun run = new();
        RenderFrame frame = run.BeginFrame();
        for (int i = 0; i < 31; i++)
        {
            run.Graph.Write(frame, _light, _viewSize);
        }

        ImageRef last = run.Graph.Write(frame, _light, _viewSize);

        Assert.True(last.IsNone);
        Assert.Equal([(RenderFailureKind.Pass, "An image was not written")], frame.Failures.ToArray());
    }

    [Fact]
    public void AFrameHasNoMoreThan256Images()
    {
        using RenderTestRun run = new();
        RenderFrame frame = run.BeginFrame();
        for (int i = 0; i < 256; i++)
        {
            run.Graph.Read(frame, CreateImage($"Image {i}"));
        }

        ImageRef last = run.Graph.Read(frame, _light);

        Assert.True(last.IsNone);
        Assert.Equal([(RenderFailureKind.Resource, "Images were not made")], frame.Failures.ToArray());
    }

    [Fact]
    public void AnImageThatTheGpuHasNoRoomForIsNone()
    {
        using RenderTestRun run = new();
        RenderFrame frame = run.BeginFrame();
        // The table of the images is there, so the texture alone is not made.
        run.Graph.Read(frame, _light);
        run.Api.IsFull = true;

        ImageRef written = run.Graph.Write(frame, _light, _viewSize);

        Assert.True(written.IsNone);
        Assert.Contains(run.Lines, static line => line.Contains("Images were not made: the GPU is full.", Ordinal));
    }

    [Fact]
    public void ARunWithNoGpuHasNoImage()
    {
        using TestRun run = new();
        RenderFrame frame = TestGpu.CreateFrame(0);

        ImageRef written = run.Get<RenderGraph>().Write(frame, _light, _viewSize);

        Assert.True(written.IsNone);
        Assert.Equal([(RenderFailureKind.Resource, "Images were not made")], frame.Failures.ToArray());
    }

    [Fact]
    public void TwoImagesOfOneNameThrow()
    {
        using RenderTestRun run = new();
        RenderFrame frame = run.BeginFrame();
        run.Graph.Read(frame, _light);

        void ReadAnother() => run.Graph.Read(frame, _light with { Default = Vector4.One });

        Assert.Throws<InvalidOperationException>(ReadAnother);
    }

    [Fact]
    public void AnImageOfTheFrameBeforeThrows()
    {
        using RenderTestRun run = new();
        ImageRef old = run.Graph.Read(run.BeginFrame(), _light);
        run.Present();

        void ReadOld() => AddRead(run, "Read", _early, old);

        Assert.Throws<ArgumentException>(ReadOld);
    }

    [Fact]
    public void AnImageToReadThatAPassWritesThrows()
    {
        using RenderTestRun run = new();
        ImageRef read = run.Graph.Read(run.BeginFrame(), _light);

        void Write() => AddWrite(run, "Write", _early, read);

        Assert.Throws<ArgumentException>(Write);
    }

    [Fact]
    public void AnImageToWriteThatAPassReadsThrows()
    {
        using RenderTestRun run = new();
        ImageRef written = run.Graph.Write(run.BeginFrame(), _light, _viewSize);

        void Read() => AddRead(run, "Read", _early, written);

        Assert.Throws<ArgumentException>(Read);
    }

    private static void AddPass(RenderTestRun run, string name, RenderStage stage, GpuBuffer written) =>
        run.Graph.Compute(name, TestGpu.CreateEntry(name), new GpuConstants(1, 2), stage).Writes(written).Dispatch(1);

    private static void AddWrite(RenderTestRun run, string name, RenderStage stage, ImageRef image) =>
        run.Graph.Compute(name, TestGpu.CreateEntry(name), default, stage).Writes(image).Dispatch(1);

    private static void AddRead(RenderTestRun run, string name, RenderStage stage, ImageRef image) =>
        run
            .Graph.Compute(name, TestGpu.CreateEntry(name), default, stage)
            .Reads(image)
            .Writes(run.CreateBuffer(name))
            .Dispatch(1);

    // The row of the image in the table that the shaders read.
    private static ImageRow GetRow(RenderTestRun run, ImageRef image) =>
        run.Api.GetRows<ImageRow>(image.Table.Id)[(int)image.Slot];

    private static ImageKey CreateImage(string name) =>
        new(new ResourceHandle<GpuTexture>(name), GpuFormat.R8Unorm, new Vector4(0.5f));

    private static TextureDescription CreateDescription(string name, int size) =>
        new(new ResourceHandle<GpuTexture>(name), size, size, GpuFormat.R8G8B8A8Unorm);

    // A row of the table of the images, as the shaders read it.
    private readonly record struct ImageRow(
        Vector4 Default,
        uint Texture,
        uint FirstWrite,
        uint LayerCount,
        uint Earlier
    );
}
