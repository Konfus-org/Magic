using Magic.Graphics;
using Magic.Graphics.Api;
using Magic.Graphics.Graph;
using Magic.Graphics.Steps;
using Magic.Testing;
using Magic.Threading;
using Magic.Utils;
using Xunit;
using Log = Magic.Debugging.Log;

namespace Magic.Tests.Graphics;

/// <summary>
/// The resources of the GPU, one for each name.
/// </summary>
/// <remarks>
/// A resource is made again when its description changes, and destroyed when no frame asks for it. A kept resource
/// lacks what its step makes until a pass writes it, and again after a flush.
/// </remarks>
public sealed class GpuResourcesTests
{
    private const int ManyFrames = 10;

    [Fact]
    public void TwoAsksUnderOneNameGiveOneBuffer()
    {
        FakeGraphicsApi api = new();
        GpuResources resources = Create(api);
        BufferDescription rows = new(new ResourceHandle<GpuBuffer>("Rows"), 64);
        GpuBuffer first = resources.TryGetBuffer(rows).Value;

        GpuBuffer second = resources.TryGetBuffer(rows).Value;

        Assert.Equal(first, second);
    }

    [Fact]
    public void ABufferThatEachFrameAsksForStays()
    {
        FakeGraphicsApi api = new();
        GpuResources resources = Create(api);
        BufferDescription rows = new(new ResourceHandle<GpuBuffer>("Rows"), 64);

        for (int frame = 0; frame < ManyFrames; frame++)
        {
            resources.TryGetBuffer(rows);
            resources.Present(default);
        }

        Assert.Single(api.Buffers);
    }

    [Fact]
    public void ABufferThatNoFrameAsksForIsDestroyed()
    {
        FakeGraphicsApi api = new();
        GpuResources resources = Create(api);
        resources.TryGetBuffer(new BufferDescription(new ResourceHandle<GpuBuffer>("Rows"), 64));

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
        GpuResources resources = Create(api);
        ResourceHandle<GpuBuffer> handle = new("Rows");
        GpuBuffer small = resources.TryGetBuffer(new BufferDescription(handle, 64)).Value;

        GpuBuffer large = resources.TryGetBuffer(new BufferDescription(handle, 128)).Value;

        Assert.Equal([large], api.Buffers);
        Assert.NotEqual(small, large);
    }

    [Fact]
    public void ABufferIsNotMadeWhenTheGpuIsFull()
    {
        FakeGraphicsApi api = new() { IsFull = true };
        GpuResources resources = Create(api);

        Result<GpuBuffer> made = resources.TryGetBuffer(
            new BufferDescription(new ResourceHandle<GpuBuffer>("Rows"), 64)
        );

        Assert.False(made.Ok);
    }

    [Fact]
    public void AChangedDescriptionTakesThePlaceOfAKeptTexture()
    {
        FakeGraphicsApi api = new();
        GpuResources resources = Create(api);
        ResourceHandle<GpuTexture> handle = new("Table");
        resources.TryGetKept(new TextureDescription(handle, 8, 8, GpuFormat.R8Unorm), null, madeFrom: 1);

        GpuTexture wide = resources
            .TryGetKept(new TextureDescription(handle, 16, 8, GpuFormat.R8Unorm), null, 1)
            .Value.Resource;

        Assert.Equal([wide], api.Textures);
    }

    [Fact]
    public void AKeptTextureThatNoPassWroteIsStale()
    {
        GpuResources resources = Create(new FakeGraphicsApi());
        TextureDescription table = new(new ResourceHandle<GpuTexture>("Table"), 8, 8, GpuFormat.R8Unorm);

        Kept<GpuTexture> kept = resources.TryGetKept(table, null, madeFrom: 1).Value;

        Assert.True(kept.IsStale);
    }

    [Fact]
    public void AKeptTextureThatAPassWroteIsNotStale()
    {
        GpuResources resources = Create(new FakeGraphicsApi());
        TextureDescription table = new(new ResourceHandle<GpuTexture>("Table"), 8, 8, GpuFormat.R8Unorm);
        GpuTexture texture = resources.TryGetKept(table, null, madeFrom: 1).Value.Resource;
        resources.Present(Write(texture));

        Kept<GpuTexture> kept = resources.TryGetKept(table, null, madeFrom: 1).Value;

        Assert.False(kept.IsStale);
    }

    [Fact]
    public void AKeptTextureIsStaleWhenWhatItIsMadeFromChanges()
    {
        GpuResources resources = Create(new FakeGraphicsApi());
        TextureDescription table = new(new ResourceHandle<GpuTexture>("Table"), 8, 8, GpuFormat.R8Unorm);
        GpuTexture texture = resources.TryGetKept(table, null, madeFrom: 1).Value.Resource;
        resources.Present(Write(texture));

        Kept<GpuTexture> kept = resources.TryGetKept(table, null, madeFrom: 2).Value;

        Assert.True(kept.IsStale);
    }

    [Fact]
    public void AFlushMakesAKeptTextureStale()
    {
        GpuResources resources = Create(new FakeGraphicsApi());
        TextureDescription table = new(new ResourceHandle<GpuTexture>("Table"), 8, 8, GpuFormat.R8Unorm);
        GpuTexture texture = resources.TryGetKept(table, null, madeFrom: 1).Value.Resource;
        resources.Present(Write(texture));

        resources.Flush();

        Assert.True(resources.TryGetKept(table, null, madeFrom: 1).Value.IsStale);
    }

    [Fact]
    public void ThePreviousTextureIsNoneBeforeAFrameWroteIt()
    {
        GpuResources resources = Create(new FakeGraphicsApi());
        TextureDescription color = new(new ResourceHandle<GpuTexture>("Color"), 8, 8, GpuFormat.R8Unorm);

        GpuTexture previous = resources.TryGetPrevious(color, null).Value;

        Assert.Equal(GpuTexture.None, previous);
    }

    [Fact]
    public void ThePreviousTextureIsTheOneThatTheFrameBeforeWrote()
    {
        GpuResources resources = Create(new FakeGraphicsApi());
        TextureDescription color = new(new ResourceHandle<GpuTexture>("Color"), 8, 8, GpuFormat.R8Unorm);
        resources.TryGetPrevious(color, null);
        GpuTexture written = resources.TryGetFrameTexture(color, null).Value;
        resources.Present(Write(written));

        GpuTexture previous = resources.TryGetPrevious(color, null).Value;

        Assert.Equal(written, previous);
    }

    [Fact]
    public void AFlushForgetsThePreviousTexture()
    {
        GpuResources resources = Create(new FakeGraphicsApi());
        TextureDescription color = new(new ResourceHandle<GpuTexture>("Color"), 8, 8, GpuFormat.R8Unorm);
        resources.TryGetPrevious(color, null);
        resources.Present(Write(resources.TryGetFrameTexture(color, null).Value));

        resources.Flush();

        Assert.Equal(GpuTexture.None, resources.TryGetPrevious(color, null).Value);
    }

    [Fact]
    public void OneDescriptionGivesOneSampler()
    {
        GpuResources resources = Create(new FakeGraphicsApi());
        SamplerDescription description = default;
        GpuSampler first = resources.TryGetSampler(description).Value;

        GpuSampler second = resources.TryGetSampler(description).Value;

        Assert.Equal(first, second);
    }

    [Fact]
    public void ReloadTellsTheGpuProvider()
    {
        FakeGraphicsApi api = new();
        GpuResources resources = Create(api);

        resources.Reload(7);

        Assert.Equal([7ul], api.Reloaded);
    }

    // The resources of a run whose one thread is each engine thread, as in the tests of a gem.
    private static GpuResources Create(FakeGraphicsApi api)
    {
        Log log = new(new FakeTime());

        return new(api, new Threads(log), new RenderGraph(new RenderState(log), log));
    }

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
