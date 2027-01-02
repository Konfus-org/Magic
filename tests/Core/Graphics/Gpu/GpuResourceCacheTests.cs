using Magic.Graphics.Api;
using Magic.Graphics.Features;
using Magic.Graphics.Gpu;
using Magic.Testing;
using Magic.Utils;
using Xunit;
using Log = Magic.Debugging.Log;

namespace Magic.Tests.Graphics.Gpu;

/// <summary>
/// The assets of one type on the GPU, from their first ask until no frame asks for them.
/// </summary>
/// <remarks>
/// An asset loads at its first ask, goes on the GPU in the update after it loaded, and unloads when no frame asks for
/// it. A reload keeps what is on the GPU in use until the new value is there.
/// </remarks>
public sealed class GpuResourceCacheTests
{
    private const ulong Asset = 7;

    [Fact]
    public void TheFirstAskGivesAnAssetThatLoads()
    {
        GpuResourceCache<string, int> cache = new(new Uploader(), new Log(new FakeTime()));

        GpuResource<int> asked = cache.Get(Asset);

        Assert.Equal(GpuState.Loading, asked.State);
    }

    [Fact]
    public void AnAssetThatLoadedIsOnTheGpuAfterTheUpdate()
    {
        GpuResourceCache<string, int> cache = new(new Uploader(), new Log(new FakeTime()));
        cache.Get(Asset);

        cache.Update(TestGpu.CreateFrame(0), keepSinceSec: 0);

        Assert.Equal(GpuState.Ready, cache.Get(Asset).State);
    }

    [Fact]
    public void AnAssetThatDidNotLoadFails()
    {
        GpuResourceCache<string, int> cache = new(new Uploader { Fails = true }, new Log(new FakeTime()));
        cache.Get(Asset);

        cache.Update(TestGpu.CreateFrame(0), keepSinceSec: 0);

        Assert.Equal(GpuState.Failed, cache.Get(Asset).State);
    }

    [Fact]
    public void TheErrorOfAnAssetThatDidNotLoadIsTheReasonOfItsLoad()
    {
        GpuResourceCache<string, int> cache = new(new Uploader { Fails = true }, new Log(new FakeTime()));
        cache.Get(Asset);

        cache.Update(TestGpu.CreateFrame(0), keepSinceSec: 0);

        Assert.Equal(Uploader.Reason, cache.GetError(Asset));
    }

    [Fact]
    public void AnUploadThatWaitsForRoomLeavesTheAssetPending()
    {
        GpuResourceCache<string, int> cache = new(new Uploader { IsFull = true }, new Log(new FakeTime()));
        cache.Get(Asset);

        cache.Update(TestGpu.CreateFrame(0), keepSinceSec: 0);

        Assert.Equal(GpuState.Loading, cache.Get(Asset).State);
    }

    [Fact]
    public void AReloadKeepsWhatIsOnTheGpuInUseUntilTheNewValueIsThere()
    {
        Uploader uploader = new();
        GpuResourceCache<string, int> cache = new(uploader, new Log(new FakeTime()));
        cache.Get(Asset);
        cache.Update(TestGpu.CreateFrame(0), keepSinceSec: 0);
        int old = cache.Get(Asset).Value;

        cache.Reload(Asset);

        Assert.Equal(new GpuResource<int>(GpuState.Reloading, old), cache.Get(Asset));
    }

    [Fact]
    public void AReloadFreesTheOldValueWhenTheNewValueIsThere()
    {
        Uploader uploader = new();
        GpuResourceCache<string, int> cache = new(uploader, new Log(new FakeTime()));
        cache.Get(Asset);
        cache.Update(TestGpu.CreateFrame(0), keepSinceSec: 0);
        int old = cache.Get(Asset).Value;
        cache.Reload(Asset);

        cache.Update(TestGpu.CreateFrame(0), keepSinceSec: 0);

        Assert.Equal([old], uploader.Freed);
    }

    [Fact]
    public void AReloadGivesTheNewValueWhenItIsThere()
    {
        GpuResourceCache<string, int> cache = new(new Uploader(), new Log(new FakeTime()));
        cache.Get(Asset);
        cache.Update(TestGpu.CreateFrame(0), keepSinceSec: 0);
        int old = cache.Get(Asset).Value;
        cache.Reload(Asset);

        cache.Update(TestGpu.CreateFrame(0), keepSinceSec: 0);

        Assert.NotEqual(old, cache.Get(Asset).Value);
    }

    [Fact]
    public void AReloadThatFailsKeepsWhatIsOnTheGpu()
    {
        Uploader uploader = new();
        GpuResourceCache<string, int> cache = new(uploader, new Log(new FakeTime()));
        cache.Get(Asset);
        cache.Update(TestGpu.CreateFrame(0), keepSinceSec: 0);
        GpuResource<int> before = cache.Get(Asset);
        uploader.Fails = true;
        cache.Reload(Asset);

        cache.Update(TestGpu.CreateFrame(0), keepSinceSec: 0);

        Assert.Equal(before, cache.Get(Asset));
    }

    [Fact]
    public void AnAssetThatFailedComesOnTheGpuAfterAReloadThatWorks()
    {
        Uploader uploader = new() { Fails = true };
        GpuResourceCache<string, int> cache = new(uploader, new Log(new FakeTime()));
        cache.Get(Asset);
        cache.Update(TestGpu.CreateFrame(0), keepSinceSec: 0);
        uploader.Fails = false;
        cache.Reload(Asset);

        cache.Update(TestGpu.CreateFrame(0), keepSinceSec: 0);

        Assert.Equal(GpuState.Ready, cache.Get(Asset).State);
    }

    [Fact]
    public void AReloadThatWorksAfterAFailureCountsAsReplaced()
    {
        Uploader uploader = new() { Fails = true };
        GpuResourceCache<string, int> cache = new(uploader, new Log(new FakeTime()));
        cache.Get(Asset);
        cache.Update(TestGpu.CreateFrame(0), keepSinceSec: 0);
        uploader.Fails = false;
        cache.Reload(Asset);

        cache.Update(TestGpu.CreateFrame(0), keepSinceSec: 0);

        Assert.Equal(1, cache.ReplacedCount);
    }

    [Fact]
    public void AnAssetThatNoFrameAsksForUnloads()
    {
        Uploader uploader = new();
        GpuResourceCache<string, int> cache = new(uploader, new Log(new FakeTime()));
        cache.Get(Asset);
        cache.Update(TestGpu.CreateFrame(0), keepSinceSec: 0);
        int value = cache.Get(Asset).Value;

        cache.Update(TestGpu.CreateFrame(20), keepSinceSec: 10);

        Assert.Equal([value], uploader.Freed);
    }

    [Fact]
    public void AnAssetThatAFrameAskedForSinceTheKeepTimeStays()
    {
        Uploader uploader = new();
        GpuResourceCache<string, int> cache = new(uploader, new Log(new FakeTime()));
        cache.Get(Asset);
        cache.Update(TestGpu.CreateFrame(15), keepSinceSec: 0);
        cache.Get(Asset);

        cache.Update(TestGpu.CreateFrame(20), keepSinceSec: 10);

        Assert.Empty(uploader.Freed);
    }

    // Loads each asset at once, and gives each upload the next number as its value on the GPU.
    private sealed class Uploader : IGpuUpload<string, int>
    {
        public const string Reason = "The file is not an asset.";

        private int _uploads;

        public bool Fails { get; set; }

        public bool IsFull { get; set; }

        public List<int> Freed { get; } = [];

        public Task<Result<string>> LoadAsync(ulong id, CancellationToken cancel) =>
            Task.FromResult(Fails ? Result.Failure(Reason) : Result.Success("source"));

        public GpuResource<int> Upload(in RenderFrame frame, ulong id, string source) =>
            IsFull ? new GpuResource<int>(GpuState.Loading, 0) : new GpuResource<int>(GpuState.Ready, ++_uploads);

        public void Destroy(ulong id, int value) => Freed.Add(value);
    }
}
