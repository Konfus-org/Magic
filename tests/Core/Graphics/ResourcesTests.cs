using Magic.Graphics;
using Magic.Graphics.Api;
using Magic.Graphics.Graph;
using Magic.Graphics.Steps;
using Magic.Testing;
using Magic.Threading;
using Magic.Utils;
using Xunit;
using ProcessLog = Magic.Debugging.ProcessLog;

namespace Magic.Tests.Graphics;

/// <summary>
/// The resources of the GPU, one for each name.
/// </summary>
/// <remarks>
/// A resource is made again when its description changes, and destroyed when no frame asks for it. A kept resource
/// lacks what its step makes until a pass writes it, and again after a flush.
/// </remarks>
public sealed class ResourcesTests
{
    private const int ManyFrames = 10;

    [Fact]
    public void TwoAsksUnderOneNameGiveOneBuffer()
    {
        FakeGraphicsApi api = new();
        Resources resources = Create(api);
        BufferDescription rows = new(new ResourceHandle<GpuBuffer>("Rows"), 64);
        GpuBuffer first = resources.GetBuffer(rows).Value;

        GpuBuffer second = resources.GetBuffer(rows).Value;

        Assert.Equal(first, second);
    }

    [Fact]
    public void ABufferThatEachFrameAsksForStays()
    {
        FakeGraphicsApi api = new();
        Resources resources = Create(api);
        BufferDescription rows = new(new ResourceHandle<GpuBuffer>("Rows"), 64);

        for (int frame = 0; frame < ManyFrames; frame++)
        {
            resources.GetBuffer(rows);
            resources.Present(default);
        }

        Assert.Single(api.Buffers);
    }

    [Fact]
    public void ABufferThatNoFrameAsksForIsDestroyed()
    {
        FakeGraphicsApi api = new();
        Resources resources = Create(api);
        resources.GetBuffer(new BufferDescription(new ResourceHandle<GpuBuffer>("Rows"), 64));

        for (int frame = 0; frame < ManyFrames; frame++)
        {
            resources.Present(default);
        }

        Assert.Empty(api.Buffers);
    }

    [Fact]
    public void AnAskForMoreBytesTakesThePlaceOfTheBuffer()
    {
        FakeGraphicsApi api = new();
        Resources resources = Create(api);
        ResourceHandle<GpuBuffer> id = new("Rows");
        GpuBuffer small = resources.GetBuffer(new BufferDescription(id, 64)).Value;

        GpuBuffer large = resources.GetBuffer(new BufferDescription(id, 128)).Value;

        Assert.Equal([large], api.Buffers);
        Assert.NotEqual(small, large);
    }

    [Fact]
    public void ABufferIsNotMadeWhenTheGpuIsFull()
    {
        FakeGraphicsApi api = new() { IsFull = true };
        Resources resources = Create(api);

        Result<GpuBuffer> made = resources.GetBuffer(new BufferDescription(new ResourceHandle<GpuBuffer>("Rows"), 64));

        Assert.False(made.Ok);
    }

    [Fact]
    public void AChangedDescriptionTakesThePlaceOfAKeptTexture()
    {
        FakeGraphicsApi api = new();
        Resources resources = Create(api);
        ResourceHandle<GpuTexture> id = new("Table");
        resources.GetKept(new TextureDescription(id, 8, 8, GpuFormat.R8Unorm), null, madeFrom: 1);

        GpuTexture wide = resources
            .GetKept(new TextureDescription(id, 16, 8, GpuFormat.R8Unorm), null, 1)
            .Value.Resource;

        Assert.Equal([wide], api.Textures);
    }

    [Fact]
    public void AKeptTextureThatNoPassWroteIsStale()
    {
        Resources resources = Create(new FakeGraphicsApi());
        TextureDescription table = new(new ResourceHandle<GpuTexture>("Table"), 8, 8, GpuFormat.R8Unorm);

        Kept<GpuTexture> kept = resources.GetKept(table, null, madeFrom: 1).Value;

        Assert.True(kept.IsStale);
    }

    [Fact]
    public void AKeptTextureThatAPassWroteIsNotStale()
    {
        Resources resources = Create(new FakeGraphicsApi());
        TextureDescription table = new(new ResourceHandle<GpuTexture>("Table"), 8, 8, GpuFormat.R8Unorm);
        GpuTexture texture = resources.GetKept(table, null, madeFrom: 1).Value.Resource;
        resources.Present(Write(texture));

        Kept<GpuTexture> kept = resources.GetKept(table, null, madeFrom: 1).Value;

        Assert.False(kept.IsStale);
    }

    [Fact]
    public void AKeptTextureIsStaleWhenWhatItIsMadeFromChanges()
    {
        Resources resources = Create(new FakeGraphicsApi());
        TextureDescription table = new(new ResourceHandle<GpuTexture>("Table"), 8, 8, GpuFormat.R8Unorm);
        GpuTexture texture = resources.GetKept(table, null, madeFrom: 1).Value.Resource;
        resources.Present(Write(texture));

        Kept<GpuTexture> kept = resources.GetKept(table, null, madeFrom: 2).Value;

        Assert.True(kept.IsStale);
    }

    [Fact]
    public void AFlushMakesAKeptTextureStale()
    {
        Resources resources = Create(new FakeGraphicsApi());
        TextureDescription table = new(new ResourceHandle<GpuTexture>("Table"), 8, 8, GpuFormat.R8Unorm);
        GpuTexture texture = resources.GetKept(table, null, madeFrom: 1).Value.Resource;
        resources.Present(Write(texture));

        resources.Flush();

        Assert.True(resources.GetKept(table, null, madeFrom: 1).Value.IsStale);
    }

    [Fact]
    public void ThePreviousTextureIsNoneBeforeAFrameWroteIt()
    {
        Resources resources = Create(new FakeGraphicsApi());
        TextureDescription color = new(new ResourceHandle<GpuTexture>("Color"), 8, 8, GpuFormat.R8Unorm);

        GpuTexture previous = resources.GetPrevious(color, null).Value;

        Assert.Equal(GpuTexture.None, previous);
    }

    [Fact]
    public void ThePreviousTextureIsTheOneThatTheFrameBeforeWrote()
    {
        Resources resources = Create(new FakeGraphicsApi());
        TextureDescription color = new(new ResourceHandle<GpuTexture>("Color"), 8, 8, GpuFormat.R8Unorm);
        resources.GetPrevious(color, null);
        GpuTexture written = resources.GetFrameTexture(color, null).Value;
        resources.Present(Write(written));

        GpuTexture previous = resources.GetPrevious(color, null).Value;

        Assert.Equal(written, previous);
    }

    [Fact]
    public void AFlushForgetsThePreviousTexture()
    {
        Resources resources = Create(new FakeGraphicsApi());
        TextureDescription color = new(new ResourceHandle<GpuTexture>("Color"), 8, 8, GpuFormat.R8Unorm);
        resources.GetPrevious(color, null);
        resources.Present(Write(resources.GetFrameTexture(color, null).Value));

        resources.Flush();

        Assert.Equal(GpuTexture.None, resources.GetPrevious(color, null).Value);
    }

    [Fact]
    public void OneDescriptionGivesOneSampler()
    {
        Resources resources = Create(new FakeGraphicsApi());
        SamplerDescription description = default;
        GpuSampler first = resources.GetSampler(description).Value;

        GpuSampler second = resources.GetSampler(description).Value;

        Assert.Equal(first, second);
    }

    [Fact]
    public void ReloadTellsTheGpuProvider()
    {
        FakeGraphicsApi api = new();
        Resources resources = Create(api);

        resources.Reload(7);

        Assert.Equal([7ul], api.Reloaded);
    }

    // The resources of a run whose one thread is each engine thread, as in the tests of a gem.
    private static Resources Create(FakeGraphicsApi api) =>
        new(
            api,
            new Threads(ProcessLog.One),
            new RenderGraph(new RenderState(ProcessLog.One), ProcessLog.One),
            ProcessLog.One
        );

    // The commands of a frame with one pass, which writes the texture.
    private static GpuCommands Write(GpuTexture texture)
    {
        GpuUse[] uses =
        [
            new()
            {
                Id = texture.Id,
                IsTexture = true,
                Access = GpuAccess.ShaderWrite,
            },
        ];
        GpuPass[] passes = [new() { Name = "Write", Uses = uses }];

        int[] batchStarts = [0];

        return new GpuCommands(passes, batchStarts);
    }
}
