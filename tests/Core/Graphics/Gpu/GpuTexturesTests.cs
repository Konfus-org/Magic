using Magic.Graphics;
using Magic.Graphics.Api;
using Magic.Graphics.Gpu;
using Magic.Graphics.Graph;
using Magic.Graphics.Steps;
using Magic.Media;
using Magic.Projects;
using Magic.Testing;
using Magic.Threading;
using Xunit;

namespace Magic.Tests.Graphics.Gpu;

/// <summary>
/// The textures that materials sample, on the GPU: a texture loads at its first ask, is made and copied in an update
/// after it loaded, and is destroyed when no frame asks for it. A render texture gets a texture also when its file
/// did not load.
/// </summary>
public sealed class GpuTexturesTests
{
    private const ulong WallId = 7;

    // The id of no file of the project.
    private const ulong MissingId = 8;

    [Fact]
    public void TheFirstAskGivesATextureThatLoads()
    {
        using TestRun run = CreateRun();
        GpuTextures textures = Create(run, new FakeGraphicsApi());

        GpuState asked = textures.Get(Sample(WallId), out _, out _);

        Assert.Equal(GpuState.Loading, asked);
    }

    [Fact]
    public void ATextureThatWaitsForRoomInTheUploadRingIsPending()
    {
        using TestRun run = CreateRun();
        GpuTextures textures = Create(run, new FakeGraphicsApi { IsUploadFull = true });
        textures.Get(Sample(WallId), out _, out _);

        textures.Update(At(0), keepSinceSec: 0);

        Assert.Equal(1, textures.PendingCount);
    }

    [Fact]
    public void ATextureThatLoadedIsOnTheGpuAfterTheUpdate()
    {
        using TestRun run = CreateRun();
        GpuTextures textures = Create(run, new FakeGraphicsApi());

        GpuState state = Settle(run, textures, Sample(WallId));

        Assert.Equal(GpuState.Ready, state);
    }

    [Fact]
    public void ATextureThatDidNotLoadFails()
    {
        using TestRun run = CreateRun();
        GpuTextures textures = Create(run, new FakeGraphicsApi());

        GpuState state = Settle(run, textures, Sample(MissingId));

        Assert.Equal(GpuState.Failed, state);
    }

    [Fact]
    public void ATextureFailsWhenTheGpuIsFull()
    {
        using TestRun run = CreateRun();
        GpuTextures textures = Create(run, new FakeGraphicsApi { IsFull = true });

        GpuState state = Settle(run, textures, Sample(WallId));

        Assert.Equal(GpuState.Failed, state);
    }

    [Fact]
    public void ATextureThatNoFrameAsksForIsDestroyed()
    {
        FakeGraphicsApi api = new();
        using TestRun run = CreateRun();
        GpuTextures textures = Create(run, api);
        Settle(run, textures, Sample(WallId));

        textures.Update(At(20), keepSinceSec: 10);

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
                        Format = TextureFormat.Rgba8Unorm,
                        Pixels = new byte[16],
                        Levels = [new TextureLevel(2, 2, 0, 16)],
                    }
                ))
        );

    // The textures of the assets of the run, over the GPU in memory.
    private static GpuTextures Create(TestRun run, FakeGraphicsApi api) =>
        new(
            run.Get<Assets>(),
            new Resources(api, run.Get<Threads>(), new RenderGraph(new RenderState())),
            new TextureSettings()
        );

    private static MaterialParam Sample(ulong texture) => new() { Texture = new AssetHandle<Texture>(texture) };

    // Asks for the texture in each frame until it loads no more, and gives its state then. A worker loads the file,
    // so the load has no frame in which it must arrive.
    private static GpuState Settle(TestRun run, GpuTextures textures, MaterialParam param)
    {
        GpuState state = GpuState.Loading;
        run.UpdateUntil(() =>
        {
            textures.Update(At(0), keepSinceSec: 0);
            state = textures.Get(param, out _, out _);

            return state != GpuState.Loading;
        });

        return state;
    }

    // The frame of the render thread at the time sec.
    private static RenderFrame At(double sec) =>
        new(
            new Frame
            {
                Index = 0,
                AppSec = sec,
                AppDeltaSec = 0,
                SimSec = sec,
                SimDeltaSec = 0,
            },
            null,
            null,
            new RenderState()
        );
}
