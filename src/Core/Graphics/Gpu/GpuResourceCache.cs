using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Magic.Debugging;
using Magic.Graphics.Api;
using Magic.Graphics.Steps;
using Magic.Threading;
using Magic.Utils;

namespace Magic.Graphics.Gpu;

/// <summary>
/// The assets of one type on the GPU, by the id of the asset's handle: it loads each at its first ask, uploads it,
/// keeps it while frames ask for it, and unloads it when they stop.
/// </summary>
/// <remarks>
/// After Bevy's <c>RenderAssets</c> (<c>crates/bevy_render/src/render_asset.rs</c>, Bevy v0.20.1,
/// https://github.com/bevyengine/bevy/blob/v0.20.1/crates/bevy_render/src/render_asset.rs). An asset loads on a worker
/// through <see cref="IGpuUpload{TSource, T}.LoadAsync"/>, and goes on the GPU in an <see cref="Update"/> after that.
/// An asset that nothing asked for since the time that <see cref="Update"/> gets unloads. One that loads stays until it
/// has loaded. <see cref="Invalidate"/> loads an asset again, and what is on the GPU stays in use until the new one is
/// there. Render thread.
/// </remarks>
internal sealed class GpuResourceCache<TSource, T>(IGpuUpload<TSource, T> upload)
    where TSource : class
    where T : struct
{
    private readonly Dictionary<ulong, Entry> _entries = [];

    private readonly ConcurrentQueue<(ulong Id, Result<TSource> Loaded)> _loaded = new();

    // The time of the last call of Update, as RenderFrame.AppSec: the time of each ask until the next call.
    private double _nowSec;

    /// <summary>
    /// How many assets load or wait to be uploaded.
    /// </summary>
    public int PendingCount { get; private set; }

    /// <summary>
    /// Counts the changes of what <see cref="Get"/> gives: an asset that comes onto the GPU, fails, changes there or
    /// unloads.
    /// </summary>
    public int Version { get; private set; }

    /// <summary>
    /// Counts the changes of an asset that was on the GPU, such as one that loaded again: what was made from its old
    /// value, such as a heap id in a material's row, is made again.
    /// </summary>
    public int Replaced { get; private set; }

    /// <summary>
    /// The asset with <paramref name="id"/> on the GPU, or whether it loads or failed; the first ask starts to load it.
    /// </summary>
    /// <remarks>
    /// Ask in each frame that uses the asset, so that it stays on the GPU.
    /// </remarks>
    public GpuResource<T> Get(ulong id)
    {
        ref Entry entry = ref CollectionsMarshal.GetValueRefOrAddDefault(_entries, id, out bool exists);
        if (!exists)
        {
            entry = new Entry(GpuState.Loading, null, default, null, _nowSec, true, false);
            LoadAsync(id).FireAndForget();

            return new GpuResource<T>(GpuState.Loading, default);
        }

        entry = entry with { AskedSec = _nowSec };

        return new GpuResource<T>(entry.State, entry.Value);
    }

    /// <summary>
    /// Why the asset with <paramref name="id"/> did not load, or null when it did not fail to load.
    /// </summary>
    public string? GetError(ulong id) => _entries.TryGetValue(id, out Entry entry) ? entry.Error : null;

    /// <summary>
    /// Loads the asset with <paramref name="id"/> again, as its file changed, when it is here. What is on the GPU stays
    /// in use until the new one is uploaded, and when the new one fails to load.
    /// </summary>
    public void Invalidate(ulong id)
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
        LoadAsync(id).FireAndForget();
    }

    /// <summary>
    /// Takes in what loaded, unloads each asset that nothing asked for since <paramref name="keepSinceSec"/>, uploads
    /// what waits, and keeps what is on the GPU. The frame's <see cref="RenderFrame.AppSec"/> is the time of its asks.
    /// </summary>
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
                LoadAsync(done.Id).FireAndForget();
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
                Log.Error($"{done.Loaded.Error} What is on the GPU stays in use.");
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
            if (entry.State == GpuState.Ready)
                upload.Free(id, entry.Value);

            Version++;
        }

        int pending = 0;
        foreach ((ulong id, Entry entry) in _entries)
        {
            GpuResource<T> made;
            if (entry.Source is { } source)
                made = upload.Upload(frame, id, source);
            else if (entry.State == GpuState.Ready)
                made = upload.Keep(frame, id, entry.Value);
            else
            {
                if (entry.State == GpuState.Loading)
                    pending++;

                continue;
            }

            if (made.State == GpuState.Loading)
            {
                // A new value that waits for room in the upload ring leaves the old one in use.
                if (entry.State == GpuState.Ready)
                    upload.Keep(frame, id, entry.Value);

                pending++;
                continue;
            }

            if (made != new GpuResource<T>(entry.State, entry.Value))
            {
                Version++;
                if (entry.State == GpuState.Ready)
                    Replaced++;
            }

            // Written through a reference, which does not end the loop over the dictionary.
            CollectionsMarshal.GetValueRefOrNullRef(_entries, id) = entry with
            {
                State = made.State,
                Source = null,
                Value = made.Value,
            };
        }

        PendingCount = pending;
    }

    private async Task LoadAsync(ulong id) =>
        _loaded.Enqueue((id, await upload.LoadAsync(id, CancellationToken.None).ConfigureAwait(false)));

    /// <summary>
    /// An asset: whether it is on the GPU, its source while it waits to be uploaded, its value on the GPU, why it did
    /// not load, the time of the frame that last asked for it, whether it loads, and whether its file changed while it
    /// loads.
    /// </summary>
    private readonly record struct Entry(
        GpuState State,
        TSource? Source,
        T Value,
        string? Error,
        double AskedSec,
        bool IsLoading,
        bool IsStale
    );
}
