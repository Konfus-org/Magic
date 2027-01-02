using Magic.Graphics;
using Magic.Graphics.Api;
using Magic.Graphics.Graph;
using Magic.Graphics.Shaders;
using Magic.Media;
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
/// lacks what its feature makes until a pass writes it, and again after a flush.
/// </remarks>
public sealed class GpuResourcesTests
{
    private const int ManyFrames = 10;

    // The files of the shaders that draw the table: its pixel shader, its vertex shader and the shader of its material.
    private const ulong ModuleId = 7;

    private const ulong VertexModuleId = 8;

    private const ulong MaterialModuleId = 9;

    private static readonly TextureDescription _table = new(
        new ResourceHandle<GpuTexture>("Table"),
        8,
        8,
        GpuFormat.R8Unorm
    );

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
            resources.DestroyUnused();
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
            resources.DestroyUnused();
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
        resources.DestroyUnused();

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
        resources.DestroyUnused();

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
        resources.DestroyUnused();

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
        resources.DestroyUnused();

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
        resources.DestroyUnused();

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

    [Fact]
    public void AKeptTextureStaysWhileAShaderIsBuiltAgain()
    {
        FakeGraphicsApi api = new();
        GpuResources resources = Create(api);
        WriteTable(resources);
        api.ShaderStates["Draw"] = GpuState.Reloading;
        resources.Reload(ModuleId);

        resources.Present(default);
        resources.DestroyUnused();

        Assert.False(IsTableStale(resources));
    }

    [Fact]
    public void AKeptTextureIsStaleOnceAShaderIsBuiltAgain()
    {
        FakeGraphicsApi api = new();
        GpuResources resources = Create(api);
        WriteTable(resources);
        api.ShaderStates["Draw"] = GpuState.Reloading;
        resources.Reload(ModuleId);
        api.ShaderStates["Draw"] = GpuState.Ready;

        resources.Present(default);
        resources.DestroyUnused();

        Assert.True(IsTableStale(resources));
    }

    // A fast compile can end before the reload returns, so the shader is ready again and was never seen reloading.
    [Fact]
    public void AKeptTextureIsStaleOnceAShaderIsBuiltAgainWithinItsReload()
    {
        GpuResources resources = Create(new FakeGraphicsApi());
        WriteTable(resources);
        resources.Reload(ModuleId);

        resources.Present(default);
        resources.DestroyUnused();

        Assert.True(IsTableStale(resources));
    }

    [Fact]
    public void AKeptTextureIsStaleOnceTheShaderOfAMaterialIsBuiltAgain()
    {
        FakeGraphicsApi api = new();
        GpuResources resources = Create(api);
        WriteTable(resources);
        api.ShaderStates["Draw"] = GpuState.Reloading;
        resources.Reload(MaterialModuleId);
        api.ShaderStates["Draw"] = GpuState.Ready;

        resources.Present(default);
        resources.DestroyUnused();

        Assert.True(IsTableStale(resources));
    }

    [Fact]
    public void AKeptTextureIsStaleOnceAShaderThatFailedIsRepaired()
    {
        FakeGraphicsApi api = new();
        api.ShaderStates["Draw"] = GpuState.Failed;
        GpuResources resources = Create(api);
        WriteTable(resources);
        resources.Reload(ModuleId);
        api.ShaderStates["Draw"] = GpuState.Ready;

        resources.Present(default);
        resources.DestroyUnused();

        Assert.True(IsTableStale(resources));
    }

    // A vertex shader is ready before the pipeline that draws with it, whose pixel shader is of another module.
    [Fact]
    public void AKeptTextureWaitsForEachShaderThatIsBuiltAgain()
    {
        FakeGraphicsApi api = new();
        GpuResources resources = Create(api);
        WriteTable(resources);
        api.ShaderStates["Transform"] = GpuState.Reloading;
        api.ShaderStates["Draw"] = GpuState.Reloading;
        resources.Reload(VertexModuleId);
        api.ShaderStates["Transform"] = GpuState.Ready;

        resources.Present(default);
        resources.DestroyUnused();

        Assert.False(IsTableStale(resources));
    }

    [Fact]
    public void AKeptTextureThatWasWrittenAfterTheRebuildStays()
    {
        FakeGraphicsApi api = new();
        GpuResources resources = Create(api);
        WriteTable(resources);
        api.ShaderStates["Draw"] = GpuState.Reloading;
        resources.Reload(ModuleId);
        api.ShaderStates["Draw"] = GpuState.Ready;
        resources.Present(default);
        resources.DestroyUnused();
        WriteTable(resources);

        resources.Present(default);
        resources.DestroyUnused();

        Assert.False(IsTableStale(resources));
    }

    [Fact]
    public void AChangeOfAnAssetThatIsNoShaderKeepsAKeptTexture()
    {
        GpuResources resources = Create(new FakeGraphicsApi());
        WriteTable(resources);
        resources.Reload(99);

        resources.Present(default);
        resources.DestroyUnused();

        Assert.False(IsTableStale(resources));
    }

    // Writes the kept table in a frame whose feature asks for its vertex shader and for its pixel shader, which has a
    // material.
    private static void WriteTable(GpuResources resources)
    {
        AssetHandle<Shader> material = new(MaterialModuleId);
        resources.GetState(
            new ShaderEntry
            {
                Module = new AssetHandle<Shader>(VertexModuleId),
                Name = "Transform",
                Stage = ShaderStage.Vertex,
            },
            new ShaderEntry
            {
                Module = new AssetHandle<Shader>(ModuleId),
                Name = "Draw",
                Stage = ShaderStage.Pixel,
                TypeArguments = [new ShaderTypeArgument(material, "Paint")],
            }
        );
        resources.Present(Write(resources.TryGetKept(_table, null, madeFrom: 1).Value.Resource));
        resources.DestroyUnused();
    }

    private static bool IsTableStale(GpuResources resources) =>
        resources.TryGetKept(_table, null, madeFrom: 1).Value.IsStale;

    // The resources of a run whose one thread is each engine thread, as in the tests of a gem.
    private static GpuResources Create(FakeGraphicsApi api)
    {
        Log log = new(new FakeTime());

        return TestGpu.CreateResources(api, new Threads(log), log);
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
