using Magic.Graphics.Features;
using Magic.Utils;

namespace Magic.Graphics.Gpu;

// The code of one asset type for a GpuResourceCache<TSource, T>: how to load an asset, put it on the
// GPU and destroy it.
// After Bevy's RenderAsset (crates/bevy_render/src/render_asset.rs, Bevy v0.20.1,
// https://github.com/bevyengine/bevy/blob/v0.20.1/crates/bevy_render/src/render_asset.rs): Upload is its
// prepare_asset, and an upload that gives Api.GpuState.Loading is its RetryNextUpdate.
// TSource: What loads on a worker and waits to be uploaded.
// T: What the asset has on the GPU.
internal interface IGpuUpload<TSource, T>
{
    // Loads the asset with id on a worker, with all that its upload needs that can be made off the
    // render thread.
    Task<Result<TSource>> LoadAsync(ulong id, CancellationToken cancel);

    // Puts source on the GPU.
    // Api.GpuState.Loading tells that there was no room in this frame: the cache calls again in the next
    // frame with the same source.
    GpuResource<T> Upload(in RenderFrame frame, ulong id, TSource source);

    // Destroys what Upload made for the asset with id: when the asset unloads, and
    // when a new upload of it took its place.
    void Destroy(ulong id, T value);
}
