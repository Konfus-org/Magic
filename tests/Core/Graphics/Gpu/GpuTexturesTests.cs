using System.Globalization;
using System.Text;
using Magic.Graphics;
using Magic.Graphics.Api;
using Magic.Graphics.Features;
using Magic.Graphics.Gpu;
using Magic.Graphics.Graph;
using Magic.Media;
using Magic.Testing;
using Magic.Threading;
using Magic.Utils;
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

    private const ulong TargetId = 9;

    // The 16 bytes of 2 x 2 texels.
    private const string Pixels = "abcdefghijklmnop";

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

        Assert.Equal(GpuState.Loading, textures.Get(CreateParam(WallId), out _, out _));
    }

    [Fact]
    public void ThePixelsOfATextureThatLoadedAreOnTheGpu()
    {
        FakeGraphicsApi api = new();
        using TestRun run = CreateRun();
        Log log = run.Get<Log>();
        RenderGraph graph = new(new RenderState(log), log);
        GpuResources gpu = new(api, run.Get<Threads>(), graph, run.Get<Magic.Debugging.Metrics>());
        GpuTextures textures = new(run.Get<Assets>(), gpu, new TextureSettings(log), log);
        Settle(run, textures, CreateParam(WallId));

        gpu.Present(graph.Finish());
        gpu.DestroyUnused();

        Assert.Equal(Encoding.UTF8.GetBytes(Pixels), api.GetPixels(Assert.Single(api.Textures)));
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

    [Fact]
    public void ATextureThatLoadedAgainHasTheNewPixels()
    {
        FakeGraphicsApi api = new();
        using TestRun run = CreateRun();
        Log log = run.Get<Log>();
        RenderGraph graph = new(new RenderState(log), log);
        GpuResources gpu = new(api, run.Get<Threads>(), graph, run.Get<Magic.Debugging.Metrics>());
        GpuTextures textures = new(run.Get<Assets>(), gpu, new TextureSettings(log), log);
        Settle(run, textures, CreateParam(WallId));
        run.WriteAsset<Texture>("Wall.tex", WallId, "ponmlkjihgfedcba");
        Reload(run, textures, CreateParam(WallId));

        gpu.Present(graph.Finish());
        gpu.DestroyUnused();

        Assert.Equal(Encoding.UTF8.GetBytes("ponmlkjihgfedcba"), api.GetPixels(Assert.Single(api.Textures)));
    }

    [Fact]
    public void ATextureThatLoadsAgainIsInUseUntilTheNewOneIsReady()
    {
        FakeGraphicsApi api = new();
        using TestRun run = CreateRun();
        GpuTextures textures = Create(run, api);
        MaterialParam wall = CreateParam(WallId);
        Settle(run, textures, wall);
        textures.Get(wall, out uint before, out _);

        ReloadWallWithNoRoom(run, textures, api);

        textures.Get(wall, out uint during, out _);
        Assert.Equal(before, during);
    }

    [Fact]
    public void ATextureThatLoadsAgainIsNotDestroyedBeforeTheNewOneIsReady()
    {
        FakeGraphicsApi api = new();
        using TestRun run = CreateRun();
        GpuTextures textures = Create(run, api);
        MaterialParam wall = CreateParam(WallId);
        Settle(run, textures, wall);
        textures.Get(wall, out uint before, out _);

        ReloadWallWithNoRoom(run, textures, api);

        Assert.Contains(new GpuTexture(before), api.Textures);
    }

    [Fact]
    public void ATextureThatLoadedAgainWithAnotherSizeHasThatSize()
    {
        FakeGraphicsApi api = new();
        using TestRun run = CreateRun();
        GpuTextures textures = Create(run, api);
        Settle(run, textures, CreateParam(WallId));
        run.WriteAsset<Texture>("Wall.tex", WallId, "abcd");

        Reload(run, textures, CreateParam(WallId));

        Assert.Equal((1, 1), GetSize(api));
    }

    [Fact]
    public void ARenderTextureThatLoadedAgainHasItsNewSize()
    {
        FakeGraphicsApi api = new();
        using TestRun run = CreateRun();
        GpuTextures textures = Create(run, api);
        MaterialParam target = new() { RenderTexture = new AssetHandle<RenderTexture>(TargetId) };
        Settle(run, textures, target);
        run.WriteAsset<RenderTexture>("Mirror.target", TargetId, "32");

        Reload(run, textures, target);

        Assert.Equal((32, 32), GetSize(api));
    }

    [Fact]
    public void ARenderTextureWhoseFileIsGoneKeepsItsSize()
    {
        FakeGraphicsApi api = new();
        using TestRun run = CreateRun();
        GpuTextures textures = Create(run, api);
        MaterialParam target = new() { RenderTexture = new AssetHandle<RenderTexture>(TargetId) };
        Settle(run, textures, target);
        run.DeleteAsset("Mirror.target");

        Reload(run, textures, target);

        Assert.Equal((64, 64), GetSize(api));
    }

    // A run whose project holds the file of the wall and of a render texture. The text of the wall is its pixels: a
    // square of one level. The text of the render texture is its width and its height.
    private static TestRun CreateRun() =>
        new(
            [
                new TestAsset("Wall.tex", WallId, nameof(Texture), Pixels),
                new TestAsset("Mirror.target", TargetId, nameof(RenderTexture), "64"),
            ],
            static gem =>
                gem.Provides(static _ => new TextImporter<Texture>(".tex", ReadTexture))
                    .Provides(static _ => new TextImporter<RenderTexture>(".target", ReadRenderTexture))
        );

    private static Result<Texture> ReadTexture(string text)
    {
        int side = (int)Math.Sqrt(text.Length / 4);

        return Result.Success(
            new Texture
            {
                Width = side,
                Height = side,
                Format = TextureFormat.Rgba8Srgb,
                Pixels = Encoding.UTF8.GetBytes(text),
                Levels = [new TextureLevel(side, side, 0, text.Length)],
            }
        );
    }

    private static Result<RenderTexture> ReadRenderTexture(string text)
    {
        int side = int.Parse(text, CultureInfo.InvariantCulture);

        return Result.Success(new RenderTexture { Width = side, Height = side });
    }

    // Changes the file of the wall, and runs frames until its new texture loaded and waits for room in the upload ring.
    private static void ReloadWallWithNoRoom(TestRun run, GpuTextures textures, FakeGraphicsApi api)
    {
        run.WriteAsset<Texture>("Wall.tex", WallId, "ponmlkjihgfedcba");
        api.IsUploadFull = true;
        textures.Reload(WallId);
        run.UpdateUntil(() =>
        {
            textures.Update(TestGpu.CreateFrame(0), keepSinceSec: 0);

            return api.RefusedUploadCount > 0;
        });
    }

    // The size of the one texture on the GPU.
    private static (int Width, int Height) GetSize(FakeGraphicsApi api)
    {
        TextureDescription made = api.GetDescription(Assert.Single(api.Textures));

        return (made.Width, made.Height);
    }

    // Loads the texture again, as Core does when its file changed, until the new one is on the GPU or failed.
    private static void Reload(TestRun run, GpuTextures textures, MaterialParam param)
    {
        textures.Reload(WallId);
        textures.Reload(TargetId);
        run.UpdateUntil(() =>
        {
            textures.Update(TestGpu.CreateFrame(0), keepSinceSec: 0);

            return textures.Get(param, out _, out _) == GpuState.Ready;
        });
    }

    // The textures of the assets of the run, over the GPU in memory.
    private static GpuTextures Create(TestRun run, FakeGraphicsApi api)
    {
        Log log = run.Get<Log>();

        return new(
            run.Get<Assets>(),
            TestGpu.CreateResources(api, run.Get<Threads>(), log),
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
