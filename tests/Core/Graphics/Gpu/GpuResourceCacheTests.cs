using Magic.Graphics;
using Magic.Graphics.Api;
using Magic.Graphics.Gpu;
using Magic.Graphics.Graph;
using Magic.Graphics.Steps;
using Magic.Projects;
using Magic.Testing;
using Magic.Threading;
using Magic.Utils;
using Xunit;

namespace Magic.Tests.Graphics.Gpu;

/// <summary>
/// The assets of one type on the GPU: an asset loads at its first ask, goes on the GPU in the update after it loaded,
/// and unloads when no frame asks for it. A reload keeps what is on the GPU in use until the new value is there.
/// </summary>
public sealed class GpuResourceCacheTests
{
    private const ulong Asset = 7;

    [Fact]
    public void TheFirstAskGivesAnAssetThatLoads()
    {
        GpuResourceCache<string, int> cache = new(CreateResources(), new Uploader());

        GpuResource<int> asked = cache.Get(Asset);

        Assert.Equal(GpuState.Loading, asked.State);
    }

    [Fact]
    public void AnAssetThatLoadedIsOnTheGpuAfterTheUpdate()
    {
        GpuResourceCache<string, int> cache = new(CreateResources(), new Uploader());
        cache.Get(Asset);

        cache.Update(At(0), keepSinceSec: 0);

        Assert.Equal(GpuState.Ready, cache.Get(Asset).State);
    }

    [Fact]
    public void AnAssetThatDidNotLoadFails()
    {
        GpuResourceCache<string, int> cache = new(CreateResources(), new Uploader { Fails = true });
        cache.Get(Asset);

        cache.Update(At(0), keepSinceSec: 0);

        Assert.Equal(GpuState.Failed, cache.Get(Asset).State);
        Assert.NotNull(cache.GetError(Asset));
    }

    [Fact]
    public void AnUploadThatWaitsForRoomLeavesTheAssetPending()
    {
        GpuResourceCache<string, int> cache = new(CreateResources(), new Uploader { IsFull = true });
        cache.Get(Asset);

        cache.Update(At(0), keepSinceSec: 0);

        Assert.Equal(1, cache.PendingCount);
    }

    [Fact]
    public void AReloadKeepsWhatIsOnTheGpuInUseUntilTheNewValueIsThere()
    {
        Uploader uploader = new();
        GpuResourceCache<string, int> cache = new(CreateResources(), uploader);
        cache.Get(Asset);
        cache.Update(At(0), keepSinceSec: 0);
        int old = cache.Get(Asset).Value;

        cache.Reload(Asset);

        Assert.Equal(new GpuResource<int>(GpuState.Reloading, old), cache.Get(Asset));
    }

    [Fact]
    public void AReloadFreesTheOldValueWhenTheNewValueIsThere()
    {
        Uploader uploader = new();
        GpuResourceCache<string, int> cache = new(CreateResources(), uploader);
        cache.Get(Asset);
        cache.Update(At(0), keepSinceSec: 0);
        int old = cache.Get(Asset).Value;
        cache.Reload(Asset);

        cache.Update(At(0), keepSinceSec: 0);

        Assert.Equal([old], uploader.Freed);
        Assert.NotEqual(old, cache.Get(Asset).Value);
    }

    [Fact]
    public void AReloadThatFailsKeepsWhatIsOnTheGpu()
    {
        Uploader uploader = new();
        GpuResourceCache<string, int> cache = new(CreateResources(), uploader);
        cache.Get(Asset);
        cache.Update(At(0), keepSinceSec: 0);
        GpuResource<int> before = cache.Get(Asset);
        uploader.Fails = true;
        cache.Reload(Asset);

        cache.Update(At(0), keepSinceSec: 0);

        Assert.Equal(before, cache.Get(Asset));
    }

    [Fact]
    public void AnAssetThatFailedComesOnTheGpuAfterAReloadThatWorks()
    {
        Uploader uploader = new() { Fails = true };
        GpuResourceCache<string, int> cache = new(CreateResources(), uploader);
        cache.Get(Asset);
        cache.Update(At(0), keepSinceSec: 0);
        uploader.Fails = false;
        cache.Reload(Asset);

        cache.Update(At(0), keepSinceSec: 0);

        Assert.Equal(GpuState.Ready, cache.Get(Asset).State);
        Assert.Equal(1, cache.Replaced);
    }

    [Fact]
    public void AnAssetThatNoFrameAsksForUnloads()
    {
        Uploader uploader = new();
        GpuResourceCache<string, int> cache = new(CreateResources(), uploader);
        cache.Get(Asset);
        cache.Update(At(0), keepSinceSec: 0);
        int value = cache.Get(Asset).Value;

        cache.Update(At(20), keepSinceSec: 10);

        Assert.Equal([value], uploader.Freed);
    }

    [Fact]
    public void AnAssetThatAFrameAskedForSinceTheKeepTimeStays()
    {
        Uploader uploader = new();
        GpuResourceCache<string, int> cache = new(CreateResources(), uploader);
        cache.Get(Asset);
        cache.Update(At(15), keepSinceSec: 0);
        cache.Get(Asset);

        cache.Update(At(20), keepSinceSec: 10);

        Assert.Empty(uploader.Freed);
    }

    private static Resources CreateResources() =>
        new(new FakeGraphicsApi(), new Threads(), new RenderGraph(new RenderState()));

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

    /// <summary>
    /// Loads each asset at once, and gives each upload the next number as its value on the GPU.
    /// </summary>
    private sealed class Uploader : IGpuUpload<string, int>
    {
        private int _uploads;

        public bool Fails { get; set; }

        public bool IsFull { get; set; }

        public List<int> Freed { get; } = [];

        public Task<Result<string>> LoadAsync(ulong id, CancellationToken cancel) =>
            Task.FromResult(Fails ? Result.Failure("The file is not an asset.") : Result.Success("source"));

        public GpuResource<int> Upload(ulong id, string source) =>
            IsFull ? new GpuResource<int>(GpuState.Loading, 0) : new GpuResource<int>(GpuState.Ready, ++_uploads);

        public void Free(ulong id, int value) => Freed.Add(value);
    }
}
