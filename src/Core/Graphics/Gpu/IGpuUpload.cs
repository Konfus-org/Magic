using Magic.Graphics.Steps;
using Magic.Utils;

namespace Magic.Graphics.Gpu;

/// <summary>
/// The code of one asset type for a <see cref="GpuResourceCache{TSource, T}"/>: how to load an asset, put it on the
/// GPU, keep it there and free it.
/// </summary>
/// <remarks>
/// After Bevy's <c>RenderAsset</c> (<c>crates/bevy_render/src/render_asset.rs</c>, Bevy v0.20.1,
/// https://github.com/bevyengine/bevy/blob/v0.20.1/crates/bevy_render/src/render_asset.rs): <see cref="Upload"/> is its
/// <c>prepare_asset</c>, and an upload that gives <see cref="Api.GpuState.Loading"/> is its <c>RetryNextUpdate</c>.
/// </remarks>
/// <typeparam name="TSource">What loads on a worker and waits to be uploaded.</typeparam>
/// <typeparam name="T">What the asset has on the GPU.</typeparam>
internal interface IGpuUpload<TSource, T>
    where T : struct
{
    /// <summary>
    /// Loads the asset with <paramref name="id"/> on a worker, with all that its upload needs that can be made off the
    /// render thread.
    /// </summary>
    Task<Result<TSource>> LoadAsync(ulong id, CancellationToken cancel);

    /// <summary>
    /// Puts <paramref name="source"/> on the GPU. <see cref="Api.GpuState.Loading"/> tells that there was no room in this
    /// frame: the cache calls again in the next frame with the same source.
    /// </summary>
    GpuResource<T> Upload(in RenderFrame frame, ulong id, TSource source);

    /// <summary>
    /// Keeps <paramref name="value"/> on the GPU for this frame. The cache calls it in each frame for each asset on the
    /// GPU that it did not upload in that frame.
    /// </summary>
    GpuResource<T> Keep(in RenderFrame frame, ulong id, T value);

    /// <summary>
    /// Frees what <see cref="Upload"/> made for the asset with <paramref name="id"/>.
    /// </summary>
    void Free(ulong id, T value);
}
