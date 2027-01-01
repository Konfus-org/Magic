using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Magic.Debugging;
using Magic.Graphics.Api;
using Magic.Graphics.Features;
using Magic.Threading;
using Magic.Utils;

namespace Magic.Graphics.Gpu;

// The assets of one type on the GPU, by the id of the asset's handle: it loads each at its first ask, uploads it,
// keeps it while frames ask for it, and unloads it when they stop.
// After Bevy's RenderAssets (crates/bevy_render/src/render_asset.rs, Bevy v0.20.1,
// https://github.com/bevyengine/bevy/blob/v0.20.1/crates/bevy_render/src/render_asset.rs). An asset loads on a worker
// through IGpuUpload<TSource, T>.LoadAsync, and goes on the GPU in an Update after that.
// An asset that nothing asked for since the time that Update gets unloads. One that loads stays until it
// has loaded. Reload loads an asset again: what is on the GPU stays in use until the new one is there,
// and is destroyed then. Until then its state is GpuState.Reloading. Render thread.
internal sealed class GpuResourceCache<TSource, T>(IGpuUpload<TSource, T> upload, Log log)
    where TSource : class
{
    private readonly Dictionary<ulong, Entry> _entries = [];

    private readonly ConcurrentQueue<(ulong Id, Result<TSource> Loaded)> _loaded = new();

    // The time of the last call of Update, as RenderFrame.AppSec: the time of each ask until the next call.
    private double _nowSec;

    // How many assets load or wait to be uploaded.
    public int PendingCount { get; private set; }

    // Counts the changes of what Get gives: an asset that comes onto the GPU, fails, is replaced there
    // or unloads.
    public int Version { get; private set; }

    // Counts the assets that were replaced on the GPU, or came onto it after they failed, as each loaded again: what
    // was made from the old value or from the failure, such as a heap id in a material's row, is made again.
    public int ReplacedCount { get; private set; }

    // The asset with id on the GPU, or whether it loads or failed; the first ask starts to load it.
    // Ask in each frame that uses the asset, so that it stays on the GPU.
    public GpuResource<T> Get(ulong id)
    {
        ref Entry entry = ref CollectionsMarshal.GetValueRefOrAddDefault(_entries, id, out bool exists);
        entry = entry with { AskedSec = _nowSec, IsLoading = entry.IsLoading || !exists };
        GpuResource<T> asked = new(entry.Given, entry.Value);
        if (!exists)
            LoadAsync(id).FireAndForget(log);

        return asked;
    }

    // Why the asset with id did not load, or null when it did not fail to load.
    public string? GetError(ulong id) => _entries.TryGetValue(id, out Entry entry) ? entry.Error : null;

    // Loads the asset with id again, as its file changed, when it is here.
    // What is on the GPU stays in use until the new one is uploaded, and when the new one fails.
    public void Reload(ulong id)
    {
        ref Entry entry = ref CollectionsMarshal.GetValueRefOrNullRef(_entries, id);
        if (Unsafe.IsNullRef(ref entry))
            return;

        // A load that runs read the file before it changed, so it loads again as it lands.
        if (entry.IsLoading)
        {
            entry = entry with { IsStale = true };

            return;
        }

        entry = entry with { Source = null, IsLoading = true };
        LoadAsync(id).FireAndForget(log);
    }

    // Takes in what loaded, unloads each asset that nothing asked for since keepSinceSec, uploads
    // what waits, and keeps what is on the GPU.
    // The frame's RenderFrame.AppSec is the time of its asks.
    public void Update(in RenderFrame frame, double keepSinceSec)
    {
        _nowSec = frame.AppSec;
        while (_loaded.TryDequeue(out (ulong Id, Result<TSource> Loaded) done))
        {
            // An asset that loads stays, so its entry is there.
            ref Entry loading = ref CollectionsMarshal.GetValueRefOrNullRef(_entries, done.Id);
            if (loading.IsStale)
            {
                loading = loading with { IsStale = false };
                LoadAsync(done.Id).FireAndForget(log);

                continue;
            }

            loading = loading with { IsLoading = false };
            if (done.Loaded.Ok)
            {
                loading = loading with { Source = done.Loaded.Value };

                continue;
            }

            if (loading.State == GpuState.Ready)
            {
                log.Error($"{done.Loaded.Error} What is on the GPU stays in use.");

                continue;
            }

            loading = loading with { State = GpuState.Failed, Error = done.Loaded.Error };
            Version++;
        }

        // A dictionary lets its loop remove the entry that it is at.
        foreach ((ulong id, Entry entry) in _entries)
        {
            if (entry.IsLoading || entry.State == GpuState.Loading || entry.AskedSec >= keepSinceSec)
                continue;

            _entries.Remove(id);
            if (entry is { State: GpuState.Ready, Value: { } unloaded })
                upload.Destroy(id, unloaded);

            Version++;
        }

        int pending = 0;
        foreach ((ulong id, Entry entry) in _entries)
        {
            if (entry.Source is not { } source)
            {
                pending += entry.State == GpuState.Loading ? 1 : 0;

                continue;
            }

            // A new value that waits for room in the staging ring leaves the old one in use.
            GpuResource<T> made = upload.Upload(frame, id, source);
            if (made.State == GpuState.Loading)
            {
                pending++;

                continue;
            }

            // Written through a reference, which does not end the loop over the dictionary.
            ref Entry kept = ref CollectionsMarshal.GetValueRefOrNullRef(_entries, id);
            kept = kept with { Source = null };
            if (entry.State == GpuState.Ready && made.State == GpuState.Failed)
            {
                log.Error($"The asset {id} did not go on the GPU again. What is on the GPU stays in use.");

                continue;
            }

            if (entry is { State: GpuState.Ready, Value: { } replaced })
                upload.Destroy(id, replaced);

            if (entry.State != GpuState.Loading && made.State == GpuState.Ready)
                ReplacedCount++;

            kept = kept with { State = made.State, Value = made.Value };
            Version++;
        }

        PendingCount = pending;
    }

    private async Task LoadAsync(ulong id) =>
        _loaded.Enqueue((id, await upload.LoadAsync(id, CancellationToken.None).ConfigureAwait(false)));

    // An asset: whether it is on the GPU, its source while it waits to be uploaded, its value on the GPU, why it did
    // not load, the time of the frame that last asked for it, whether it loads, and whether its file changed while it
    // loads.
    private readonly record struct Entry(
        GpuState State,
        TSource? Source,
        T? Value,
        string? Error,
        double AskedSec,
        bool IsLoading,
        bool IsStale
    )
    {
        // What the cache gives: an asset on the GPU that loads again, or waits to go on the GPU again, reloads.
        public GpuState Given =>
            State == GpuState.Ready && (IsLoading || Source is not null) ? GpuState.Reloading : State;
    }
}
