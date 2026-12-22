using Magic.Graphics.Api;
using Magic.Graphics.Steps;
using Magic.Media;
using Magic.Utils;

namespace Magic.Graphics.Gpu;

/// <summary>
/// The upload of the textures that materials sample, with their samplers, and of the render textures, through a
/// <see cref="GpuResourceCache{TSource, T}"/> each.
/// </summary>
/// <remarks>
/// A texture loads on a worker at the first ask and is copied to the GPU on the render thread, level by level. Each
/// frame asks <see cref="Resources"/> for every texture held, so it keeps them. A texture that nothing asked for in
/// <see cref="Resources.AssetUnusedSec"/> seconds unloads, and no frame then asks <see cref="Resources"/> for it, which
/// destroys it. Render thread.
/// </remarks>
internal sealed class GpuTextures : IGpuUpload<Texture, GpuTextures.HeldTexture>
{
    private readonly Assets _assets;

    private readonly Resources _gpu;

    private readonly TextureSettings _settings;

    private readonly GpuResourceCache<Texture, HeldTexture> _textures;

    private readonly GpuResourceCache<RenderTexture, HeldRenderTexture> _renderTextures;

    public GpuTextures(Assets assets, Resources gpu, TextureSettings settings)
    {
        _assets = assets;
        _gpu = gpu;
        _settings = settings;
        _textures = new GpuResourceCache<Texture, HeldTexture>(this);
        _renderTextures = new GpuResourceCache<RenderTexture, HeldRenderTexture>(new RenderTextureUpload(assets, gpu));
    }

    /// <summary>
    /// How many textures and render textures load or wait to be copied.
    /// </summary>
    public int PendingCount => _textures.PendingCount + _renderTextures.PendingCount;

    /// <summary>
    /// Counts the changes of what <see cref="Get"/> gives: a texture that comes to the GPU, fails or unloads, and a
    /// render texture that gets its texture.
    /// </summary>
    public int Version => _textures.Version + _renderTextures.Version;

    /// <summary>
    /// Counts the changes of a texture that was on the GPU: a row that holds its heap id is packed again.
    /// </summary>
    public int Replaced => _textures.Replaced + _renderTextures.Replaced;

    /// <summary>
    /// Loads the texture or render texture with <paramref name="id"/> again, as its file changed.
    /// </summary>
    public void Invalidate(ulong id)
    {
        _textures.Invalidate(id);
        _renderTextures.Invalidate(id);
    }

    /// <summary>
    /// Takes in what loaded, unloads each texture that nothing asked for since <paramref name="keepSinceSec"/>, copies
    /// the textures that wait, and asks for every texture held. The frame's <see cref="RenderFrame.AppSec"/> is the
    /// time of its asks.
    /// </summary>
    public void Update(in RenderFrame frame, double keepSinceSec)
    {
        _textures.Update(frame, keepSinceSec);
        _renderTextures.Update(frame, keepSinceSec);
    }

    /// <summary>
    /// The texture that <paramref name="param"/> samples, with its sampler, or whether it loads or failed; the first
    /// ask starts to load it.
    /// </summary>
    /// <remarks>
    /// Ask in each frame that uses the texture, so that it stays on the GPU.
    /// </remarks>
    public GpuState Get(MaterialParam param, out uint texture, out uint sampler)
    {
        texture = 0;
        sampler = 0;
        if (param.RenderTexture != AssetHandle<RenderTexture>.None)
        {
            GpuTexture target = GetRenderTarget(param.RenderTexture).Texture;
            if (target.IsNone)
                return GpuState.Loading;

            texture = target.Id;
            sampler = GetSampler(TextureFilter.Linear, TextureWrap.Clamp).Id;

            return GpuState.Ready;
        }

        GpuResource<HeldTexture> held = _textures.Get(param.Texture.Id);
        texture = held.Value.Texture.Id;
        sampler = held.Value.Sampler.Id;

        return held.State;
    }

    /// <summary>
    /// The texture that a camera draws into for <paramref name="renderTexture"/>, and its size, or none while it loads.
    /// </summary>
    public (GpuTexture Texture, TextureDescription Description) GetRenderTarget(
        AssetHandle<RenderTexture> renderTexture
    )
    {
        HeldRenderTexture held = _renderTextures.Get(renderTexture.Id).Value;

        return (held.Texture, held.Description);
    }

    public Task<Result<Texture>> LoadAsync(ulong id, CancellationToken cancel) =>
        _assets.LoadAsync(new AssetHandle<Texture>(id), null, cancel);

    public GpuResource<HeldTexture> Upload(in RenderFrame frame, ulong id, Texture source)
    {
        GpuFormat format = source.Format switch
        {
            TextureFormat.Rgba8Srgb => GpuFormat.R8G8B8A8Srgb,
            TextureFormat.Bc7Unorm => GpuFormat.Bc7Unorm,
            TextureFormat.Bc7Srgb => GpuFormat.Bc7Srgb,
            TextureFormat.Rgba8Unorm => GpuFormat.R8G8B8A8Unorm,
            _ => GpuFormat.R8G8B8A8Unorm,
        };
        TextureDescription description = new(
            new ResourceHandle<GpuTexture>($"Texture {id}"),
            source.Width,
            source.Height,
            format,
            TextureUsages.Sampled | TextureUsages.CopyDestination,
            source.Levels.Length
        );
        Result<GpuTexture> made = _gpu.GetTexture(description);
        if (!made.Ok)
            return new GpuResource<HeldTexture>(GpuState.Failed, default);

        // A level that the upload ring has no room for is copied again in the next frame, with the levels before it.
        for (int level = 0; level < source.Levels.Length; level++)
        {
            TextureLevel at = source.Levels[level];
            if (!_gpu.Upload(made.Value, source.Pixels.Span.Slice(at.Offset, at.Size), level, true))
                return new GpuResource<HeldTexture>(GpuState.Loading, default);
        }

        HeldTexture held = new(description, made.Value, GetSampler(source.Import.Filter, source.Import.Wrap));

        return new GpuResource<HeldTexture>(GpuState.Ready, held);
    }

    public GpuResource<HeldTexture> Keep(in RenderFrame frame, ulong id, HeldTexture value)
    {
        Result<GpuTexture> made = _gpu.GetTexture(value.Description);

        return made.Ok
            ? new GpuResource<HeldTexture>(GpuState.Ready, value with { Texture = made.Value })
            : new GpuResource<HeldTexture>(GpuState.Failed, default);
    }

    /// <summary>
    /// Does nothing: <see cref="Resources"/> destroys the texture when no frame asks for it.
    /// </summary>
    public void Free(ulong id, HeldTexture value) { }

    private GpuSampler GetSampler(TextureFilter ofAsset, TextureWrap wrap)
    {
        TextureFilter filter = _settings.Filter switch
        {
            TextureFilterChoice.Nearest => TextureFilter.Nearest,
            TextureFilterChoice.Linear => TextureFilter.Linear,
            TextureFilterChoice.Asset => ofAsset,
            _ => ofAsset,
        };
        Result<GpuSampler> made = _gpu.GetSampler(
            new SamplerDescription
            {
                Filter = filter,
                Wrap = wrap,
                MipFilter = filter,
                Anisotropy = filter == TextureFilter.Linear ? _settings.Anisotropy : 1,
            }
        );

        return made.Ok ? made.Value : GpuSampler.None;
    }

    /// <summary>
    /// A texture on the GPU: how it is made, its texture and its sampler.
    /// </summary>
    internal readonly record struct HeldTexture(TextureDescription Description, GpuTexture Texture, GpuSampler Sampler);

    /// <summary>
    /// A render texture on the GPU: how its texture is made, and the texture.
    /// </summary>
    private readonly record struct HeldRenderTexture(TextureDescription Description, GpuTexture Texture);

    /// <summary>
    /// The upload of a render texture: a texture that a camera draws into and materials sample.
    /// </summary>
    private sealed class RenderTextureUpload(Assets assets, Resources gpu)
        : IGpuUpload<RenderTexture, HeldRenderTexture>
    {
        public async Task<Result<RenderTexture>> LoadAsync(ulong id, CancellationToken cancel)
        {
            Result<RenderTexture> loaded = await assets
                .LoadAsync(new AssetHandle<RenderTexture>(id), null, cancel)
                .ConfigureAwait(false);

            // A render texture that did not load is one of the default size, so its camera still draws.
            return loaded.Ok ? loaded : Result.Success(new RenderTexture());
        }

        public GpuResource<HeldRenderTexture> Upload(in RenderFrame frame, ulong id, RenderTexture source)
        {
            TextureDescription description = new(
                new ResourceHandle<GpuTexture>($"Render texture {id}"),
                Math.Max(source.Width, 1),
                Math.Max(source.Height, 1),
                GpuFormat.R8G8B8A8Srgb,
                TextureUsages.Sampled | TextureUsages.CopyDestination | TextureUsages.ColorTarget
            );

            return Keep(frame, id, new HeldRenderTexture(description, GpuTexture.None));
        }

        public GpuResource<HeldRenderTexture> Keep(in RenderFrame frame, ulong id, HeldRenderTexture value)
        {
            Result<GpuTexture> made = gpu.GetTexture(value.Description);

            return made.Ok
                ? new GpuResource<HeldRenderTexture>(GpuState.Ready, value with { Texture = made.Value })
                : new GpuResource<HeldRenderTexture>(GpuState.Failed, default);
        }

        /// <summary>
        /// Does nothing: <see cref="Resources"/> destroys the texture when no frame asks for it.
        /// </summary>
        public void Free(ulong id, HeldRenderTexture value) { }
    }
}
