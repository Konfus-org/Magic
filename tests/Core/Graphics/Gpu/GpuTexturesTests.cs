using Magic.Graphics;
using Magic.Graphics.Api;
using Magic.Graphics.Gpu;
using Magic.Graphics.Graph;
using Magic.Graphics.Steps;
using Magic.Media;
using Magic.Testing;
using Magic.Threading;
using Xunit;
using Log = Magic.Debugging.Log;

namespace Magic.Tests.Graphics.Gpu;

/// <summary>
/// The textures that materials sample, on the GPU, from their first ask until no frame asks for them.
/// </summary>
/// <remarks>
/// A texture loads at its first ask, is made and copied in an update after it loaded, and is destroyed when no frame
/// asks for it. A render texture gets a texture also when its file did not load.
/// </remarks>
public sealed class GpuTexturesTests
{
    private const ulong WallId = 7;

    // The id of no file of the project.
    private const ulong MissingId = 8;

    private static readonly byte[] _pixels = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16];

    [Fact]
    public void TheFirstAskGivesATextureThatLoads()
    {
        using TestRun run = CreateRun();
        GpuTextures textures = Create(run, new FakeGraphicsApi());

        GpuState asked = textures.Get(CreateParam(WallId), out _, out _);

        Assert.Equal(GpuState.Loading, asked);
    }

    [Fact]
    public void ATextureThatWaitsForRoomInTheUploadRingIsPending()
    {
        using TestRun run = CreateRun();
        GpuTextures textures = Create(run, new FakeGraphicsApi { IsUploadFull = true });
        textures.Get(CreateParam(WallId), out _, out _);

        textures.Update(TestGpu.CreateFrame(0), keepSinceSec: 0);

        Assert.Equal(1, textures.PendingCount);
    }

    [Fact]
    public void ThePixelsOfATextureThatLoadedAreOnTheGpu()
    {
        FakeGraphicsApi api = new();
        using TestRun run = CreateRun();
        Log log = run.Get<Log>();
        RenderGraph graph = new(new RenderState(log), log);
        GpuResources gpu = new(api, run.Get<Threads>(), graph);
        GpuTextures textures = new(run.Get<Assets>(), gpu, new TextureSettings(log), log);
        Settle(run, textures, CreateParam(WallId));

        gpu.Present(graph.Finish());

        Assert.Equal(_pixels, api.GetPixels(Assert.Single(api.Textures)));
    }

    [Fact]
    public void ATextureHasTheFormatOfItsAsset()
    {
        FakeGraphicsApi api = new();
        using TestRun run = CreateRun();
        GpuTextures textures = Create(run, api);

        Settle(run, textures, CreateParam(WallId));

        Assert.Equal(GpuFormat.R8G8B8A8Srgb, api.GetDescription(Assert.Single(api.Textures)).Format);
    }

    [Fact]
    public void ATextureThatDidNotLoadFails()
    {
        using TestRun run = CreateRun();
        GpuTextures textures = Create(run, new FakeGraphicsApi());

        GpuState state = Settle(run, textures, CreateParam(MissingId));

        Assert.Equal(GpuState.Failed, state);
    }

    [Fact]
    public void ATextureFailsWhenTheGpuIsFull()
    {
        using TestRun run = CreateRun();
        GpuTextures textures = Create(run, new FakeGraphicsApi { IsFull = true });

        GpuState state = Settle(run, textures, CreateParam(WallId));

        Assert.Equal(GpuState.Failed, state);
    }

    [Fact]
    public void ATextureThatNoFrameAsksForIsDestroyed()
    {
        FakeGraphicsApi api = new();
        using TestRun run = CreateRun();
        GpuTextures textures = Create(run, api);
        Settle(run, textures, CreateParam(WallId));

        textures.Update(TestGpu.CreateFrame(20), keepSinceSec: 10);

        Assert.Empty(api.Textures);
    }

    [Fact]
    public void ARenderTextureWhoseFileDidNotLoadStillGetsATexture()
    {
        using TestRun run = CreateRun();
        GpuTextures textures = Create(run, new FakeGraphicsApi());
        MaterialParam target = new() { RenderTexture = new AssetHandle<RenderTexture>(MissingId) };

        GpuState state = Settle(run, textures, target);

        Assert.Equal(GpuState.Ready, state);
    }

    // A run whose project holds the file of the wall: a texture of 2 x 2 texels with one level.
    private static TestRun CreateRun() =>
        new(
            [new TestAsset("Wall.tex", WallId, nameof(Texture))],
            gem =>
                gem.Provides(_ => new FixedImporter<Texture>(
                    ".tex",
                    new Texture
                    {
                        Width = 2,
                        Height = 2,
                        Format = TextureFormat.Rgba8Srgb,
                        Pixels = _pixels,
                        Levels = [new TextureLevel(2, 2, 0, 16)],
                    }
                ))
        );

    // The textures of the assets of the run, over the GPU in memory.
    private static GpuTextures Create(TestRun run, FakeGraphicsApi api)
    {
        Log log = run.Get<Log>();

        return new(
            run.Get<Assets>(),
            new GpuResources(api, run.Get<Threads>(), new RenderGraph(new RenderState(log), log)),
            new TextureSettings(log),
            log
        );
    }

    private static MaterialParam CreateParam(ulong texture) => new() { Texture = new AssetHandle<Texture>(texture) };

    // Asks for the texture in each frame until it loads no more, and gives its state then. A worker loads the file,
    // so the load has no frame in which it must arrive.
    private static GpuState Settle(TestRun run, GpuTextures textures, MaterialParam param)
    {
        GpuState state = GpuState.Loading;
        run.UpdateUntil(() =>
        {
            textures.Update(TestGpu.CreateFrame(0), keepSinceSec: 0);
            state = textures.Get(param, out _, out _);

            return state != GpuState.Loading;
        });

        return state;
    }
}
