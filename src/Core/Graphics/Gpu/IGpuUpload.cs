using Magic.Graphics.Steps;
using Magic.Utils;

namespace Magic.Graphics.Gpu;

/// <summary>
/// The code of one asset type for a <see cref="GpuResourceCache{TSource, T}"/>: how to load an asset, put it on the
/// GPU and destroy it.
/// </summary>
/// <remarks>
/// After Bevy's <c>RenderAsset</c> (<c>crates/bevy_render/src/render_asset.rs</c>, Bevy v0.20.1,
/// https://github.com/bevyengine/bevy/blob/v0.20.1/crates/bevy_render/src/render_asset.rs): <see cref="Upload"/> is its
/// <c>prepare_asset</c>, and an upload that gives <see cref="Api.GpuState.Loading"/> is its <c>RetryNextUpdate</c>.
/// </remarks>
/// <typeparam name="TSource">What loads on a worker and waits to be uploaded.</typeparam>
/// <typeparam name="T">What the asset has on the GPU.</typeparam>
internal interface IGpuUpload<TSource, T>
{
    /// <summary>
    /// Loads the asset with <paramref name="id"/> on a worker, with all that its upload needs that can be made off the
    /// render thread.
    /// </summary>
    Task<Result<TSource>> LoadAsync(ulong id, CancellationToken cancel);

    /// <summary>
    /// Puts <paramref name="source"/> on the GPU.
    /// </summary>
    /// <remarks>
    /// <see cref="Api.GpuState.Loading"/> tells that there was no room in this frame: the cache calls again in the next
    /// frame with the same source.
    /// </remarks>
    GpuResource<T> Upload(in RenderFrame frame, ulong id, TSource source);

    /// <summary>
    /// Destroys what <see cref="Upload"/> made for the asset with <paramref name="id"/>: when the asset unloads, and
    /// when a new upload of it took its place.
    /// </summary>
    void Destroy(ulong id, T value);
}
