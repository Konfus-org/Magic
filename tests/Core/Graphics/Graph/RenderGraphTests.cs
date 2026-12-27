using System.Drawing;
using System.Linq;
using Magic.Graphics.Api;
using Magic.Graphics.Graph;
using Magic.Graphics.Shaders;
using Magic.Graphics.Steps;
using Magic.Media;
using Magic.Testing;
using Magic.Utils;
using Xunit;

namespace Magic.Tests.Graphics.Graph;

/// <summary>
/// The passes of a frame in the order that they run, and what a step gets from the GPU for them.
/// </summary>
public sealed class RenderGraphTests
{
    private static readonly RenderStage _early = new(10);

    private static readonly RenderStage _late = new(20);

    private static readonly BufferDescription _rows = new(new ResourceHandle<GpuBuffer>("Rows"), 64);

    [Fact]
    public void APassHasItsNameAndItsConstants()
    {
        using StepRun run = new();

        AddPass(run, "Fill", _early, run.CreateBuffer("Rows"));

        GpuPass pass = Assert.Single(run.Present());
        Assert.Equal(("Fill", new GpuConstants(1, 2)), (pass.Name, pass.Constants));
    }

    [Fact]
    public void ThePassesRunByTheirStage()
    {
        using StepRun run = new();
        GpuBuffer rows = run.CreateBuffer("Rows");
        AddPass(run, "Late", _late, rows);

        AddPass(run, "Early", _early, rows);

        Assert.Equal(["Early", "Late"], run.Present().GetNames());
    }

    [Fact]
    public void ThePassesOfAStageThatWriteOneResourceKeepTheirOrder()
    {
        using StepRun run = new();
        GpuBuffer rows = run.CreateBuffer("Rows");
        AddPass(run, "First", _early, rows);

        AddPass(run, "Second", _early, rows);

        Assert.Equal(["First", "Second"], run.Present().GetNames());
    }

    [Fact]
    public void APassThatDidNotEndIsLeftOutWithAnError()
    {
        using StepRun run = new();
        run.Graph.Compute("Open", CreateEntry("Open"), default, _early);

        AddPass(run, "Fill", _early, run.CreateBuffer("Rows"));

        Assert.Equal(["Fill"], run.Present().GetNames());
        Assert.Contains("The pass Open was never ended, so it is left out of the frame.", run.Lines);
    }

    [Fact]
    public void AFrameDoesNotRunThePassesOfTheOneBefore()
    {
        using StepRun run = new();
        AddPass(run, "Fill", _early, run.CreateBuffer("Rows"));
        run.Present();

        IReadOnlyList<GpuPass> passes = run.Present();

        Assert.Empty(passes);
    }

    [Fact]
    public void AFailedShaderFailsTheFrame()
    {
        using StepRun run = new();
        run.Api.ShaderStates["Fill"] = GpuState.Failed;
        RenderFrame frame = run.BeginFrame();

        bool isReady = run.Graph.IsReady(frame, CreateEntry("Fill"));

        Assert.False(isReady);
        Assert.Equal(RenderFailureKind.Shader, Assert.Single(frame.Failures.ToArray()).Kind);
    }

    [Fact]
    public void AShaderThatBuildsDoesNotFailTheFrame()
    {
        using StepRun run = new();
        run.Api.ShaderStates["Fill"] = GpuState.Loading;
        RenderFrame frame = run.BeginFrame();

        bool isReady = run.Graph.IsReady(frame, CreateEntry("Fill"));

        Assert.False(isReady);
        Assert.True(frame.Failures.IsEmpty);
    }

    [Theory]
    [InlineData(GpuState.Ready, GpuState.Loading, GpuState.Loading)]
    [InlineData(GpuState.Loading, GpuState.Failed, GpuState.Failed)]
    [InlineData(GpuState.Failed, GpuState.Ready, GpuState.Failed)]
    public void TheStateOfShadersIsTheWorstOfThem(GpuState first, GpuState second, GpuState state)
    {
        using StepRun run = new();
        run.Api.ShaderStates["First"] = first;
        run.Api.ShaderStates["Second"] = second;

        GpuState made = run.Graph.GetState(CreateEntry("First"), CreateEntry("Second"));

        Assert.Equal(state, made);
    }

    [Fact]
    public void AFullGpuFailsTheFrameWithNoTexture()
    {
        using StepRun run = new();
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
        using StepRun run = new();
        RenderFrame frame = run.BeginFrame();
        TextureDescription description = CreateDescription("History", 8);
        GpuTexture first = run.Graph.GetKept(frame, description).Resource;

        GpuTexture second = run.Graph.GetKept(frame.ForView(1), description).Resource;

        Assert.NotEqual(first, second);
    }

    [Fact]
    public void AFlushMakesABufferThatAPassWroteOverItsUploadStale()
    {
        using StepRun run = new();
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
        using StepRun run = new();
        RenderFrame frame = run.BeginFrame();
        run.Graph.Upload<uint>(frame, run.Graph.GetKept(frame, _rows).Resource, [1, 2]);
        run.Present();

        run.Flush();

        Assert.False(run.Graph.GetKept(run.BeginFrame(), _rows).IsStale);
    }

    [Fact]
    public void AStepReadsWhatTheRowsOfABufferName()
    {
        using StepRun run = new();
        GpuBuffer rows = run.CreateBuffer("Rows");
        GpuBuffer written = run.CreateBuffer("Written");
        GpuTexture named = run.CreateTexture("Named", new(8, 8));

        run.Graph.Link(rows, named);
        run.Graph.Compute("Read", CreateEntry("Read"), default, _early).Reads(rows).Writes(written).Dispatch(1);

        Assert.True(Assert.Single(run.Present()).Reads(named));
    }

    [Fact]
    public void ABlitNamesItsTexturesAndThePart()
    {
        using StepRun run = new();
        GpuTexture from = run.CreateTexture("From", new(8, 8));
        GpuTexture to = run.CreateTexture("To", new(8, 8));

        run.Graph.Blit(from, to, new Rectangle(1, 2, 3, 4), TextureFilter.Nearest, _early);

        GpuPass pass = Assert.Single(run.Present());
        Assert.Equal(
            (GpuCommandKind.BlitTexture, from.Id, to.Id, (1ul << 32) | 2, (3ul << 32) | 4),
            (
                pass.LastCommand.Kind,
                pass.LastCommand.Id,
                pass.LastCommand.Id2,
                pass.LastCommand.Offset2,
                pass.LastCommand.Size
            )
        );
        Assert.True(pass.Has(from, GpuAccess.CopySource) && pass.Has(to, GpuAccess.CopyDestination));
    }

    [Fact]
    public void ACopyNamesItsTextures()
    {
        using StepRun run = new();
        GpuTexture from = run.CreateTexture("From", new(8, 8));
        GpuTexture to = run.CreateTexture("To", new(8, 8));

        run.Graph.Copy(from, to, _early);

        GpuCommand copy = Assert.Single(run.Present()).LastCommand;
        Assert.Equal((GpuCommandKind.CopyTexture, from.Id, to.Id), (copy.Kind, copy.Id, copy.Id2));
    }

    [Fact]
    public void ACopyOfABufferGoesToTheLevel()
    {
        using StepRun run = new();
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
        using StepRun run = new();
        run.Graph.Clear(run.CreateBuffer("First"));

        run.Graph.Clear(run.CreateBuffer("Second"));

        Assert.Single(run.Present());
    }

    [Fact]
    public void ACopyFromWhatWasCopiedToRunsInAnotherPass()
    {
        using StepRun run = new();
        GpuTexture first = run.CreateTexture("First", new(8, 8));
        GpuTexture second = run.CreateTexture("Second", new(8, 8));
        run.Graph.Copy(first, second, _early);

        run.Graph.Copy(second, first, _early);

        Assert.Equal([first.Id, second.Id], run.Present().Select(static pass => pass.LastCommand.Id));
    }

    [Fact]
    public void ATextureThatIsReadBackGoesToTheHost()
    {
        using StepRun run = new();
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
        using StepRun run = new();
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

    private static void AddPass(StepRun run, string name, RenderStage stage, GpuBuffer written) =>
        run.Graph.Compute(name, CreateEntry(name), new GpuConstants(1, 2), stage).Writes(written).Dispatch(1);

    private static ShaderEntry CreateEntry(string name) =>
        new()
        {
            Module = new AssetHandle<Shader>(1),
            Name = name,
            Stage = ShaderStage.Compute,
        };

    private static TextureDescription CreateDescription(string name, int size) =>
        new(new ResourceHandle<GpuTexture>(name), size, size, GpuFormat.R8G8B8A8Unorm);
}
