using Magic.Debugging;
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
/// load makes its own texture, so one that loads again with another size leaves the texture in use as it is until
/// the new one is ready. A texture that nothing asked for in <see cref="GpuResources.AssetUnusedSec"/> seconds unloads,
/// which destroys it. Render thread.
/// </remarks>
internal sealed class GpuTextures : IGpuUpload<Texture, GpuTextures.HeldTexture>
{
    private readonly Assets _assets;

    private readonly GpuResources _gpu;

    private readonly TextureSettings _settings;

    private readonly GpuResourceCache<Texture, HeldTexture> _textures;

    private readonly GpuResourceCache<RenderTexture, HeldRenderTexture> _renderTextures;

    // The texture of each asset whose levels wait for room in the staging ring.
    private readonly Dictionary<ulong, GpuTexture> _waiting = [];

    public GpuTextures(Assets assets, GpuResources gpu, TextureSettings settings, Log log)
    {
        _assets = assets;
        _gpu = gpu;
        _settings = settings;
        _textures = new GpuResourceCache<Texture, HeldTexture>(this, log);
        _renderTextures = new GpuResourceCache<RenderTexture, HeldRenderTexture>(
            new RenderTextureUpload(assets, gpu, log),
            log
        );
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
    public int ReplacedCount => _textures.ReplacedCount + _renderTextures.ReplacedCount;

    /// <summary>
    /// Loads again what is here from the asset with <paramref name="id"/>, as its file changed.
    /// </summary>
    public void Reload(ulong id)
    {
        _textures.Reload(id);
        _renderTextures.Reload(id);
    }

    /// <summary>
    /// Takes in what loaded, unloads each texture that nothing asked for since <paramref name="keepSinceSec"/>, and
    /// copies the textures that wait.
    /// </summary>
    /// <remarks>
    /// The frame's <see cref="RenderFrame.AppSec"/> is the time of its asks.
    /// </remarks>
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
            GpuResource<HeldRenderTexture> target = _renderTextures.Get(param.RenderTexture.Id);
            texture = target.Value.Texture.Id;
            sampler = GetSampler(TextureFilter.Linear, TextureWrap.Clamp).Id;

            return target.State;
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
        // The texture of a try that had no room is used again, unless the asset loaded again with another shape.
        if (_waiting.Remove(id, out GpuTexture texture) && _gpu.GetDescription(texture) != description)
        {
            _gpu.Destroy(texture);
            texture = GpuTexture.None;
        }

        Result<GpuTexture> created = texture.IsNone ? _gpu.Create(description) : Result.Success(texture);
        if (!created.Ok)
            return new GpuResource<HeldTexture>(GpuState.Failed, default);

        // A level that the staging ring has no room for is copied again in the next frame, with the levels before it.
        for (int level = 0; level < source.Levels.Length; level++)
        {
            TextureLevel at = source.Levels[level];
            if (!_gpu.Upload(frame, created.Value, source.Pixels.Span.Slice(at.Offset, at.Size), level, true))
            {
                _waiting[id] = created.Value;

                return new GpuResource<HeldTexture>(GpuState.Loading, default);
            }
        }

        HeldTexture held = new(created.Value, GetSampler(source.Import.Filter, source.Import.Wrap));

        return new GpuResource<HeldTexture>(GpuState.Ready, held);
    }

    public void Destroy(ulong id, HeldTexture value)
    {
        _gpu.Destroy(value.Texture);

        // An asset that unloads while a new load of it waits for room leaves that texture too.
        if (_waiting.Remove(id, out GpuTexture waiting))
            _gpu.Destroy(waiting);
    }

    private GpuSampler GetSampler(TextureFilter ofAsset, TextureWrap wrap)
    {
        TextureFilter filter = _settings.Filter switch
        {
            TextureFilterChoice.Nearest => TextureFilter.Nearest,
            TextureFilterChoice.Linear => TextureFilter.Linear,
            TextureFilterChoice.Asset => ofAsset,
            _ => ofAsset,
        };
        Result<GpuSampler> created = _gpu.TryGetSampler(
            new SamplerDescription
            {
                Filter = filter,
                Wrap = wrap,
                MipFilter = filter,
                Anisotropy = filter == TextureFilter.Linear ? _settings.Anisotropy : 1,
            }
        );

        return created.Ok ? created.Value : GpuSampler.None;
    }

    /// <summary>
    /// A texture on the GPU, and its sampler.
    /// </summary>
    internal readonly record struct HeldTexture(GpuTexture Texture, GpuSampler Sampler);

    // A render texture on the GPU: how its texture is made, and the texture.
    private readonly record struct HeldRenderTexture(TextureDescription Description, GpuTexture Texture);

    // The upload of a render texture: a texture that a camera draws into and materials sample.
    private sealed class RenderTextureUpload(Assets assets, GpuResources gpu, Log log)
        : IGpuUpload<RenderTexture, HeldRenderTexture>
    {
        // The texture of each render texture that is on the GPU, by its id.
        private readonly Dictionary<ulong, GpuTexture> _held = [];

        public async Task<Result<RenderTexture>> LoadAsync(ulong id, CancellationToken cancel)
        {
            // Read before the wait, as only this part runs on the render thread.
            bool isHeld = _held.ContainsKey(id);
            Result<RenderTexture> loaded = await assets
                .LoadAsync(new AssetHandle<RenderTexture>(id), null, cancel)
                .ConfigureAwait(false);

            // One that is on the GPU stays as it is when its file does not load again.
            if (loaded.Ok || isHeld)
                return loaded;

            // A render texture that did not load is one of the default size, so its camera still draws.
            log.Error($"{loaded.Error} The render texture has the default size.");

            return Result.Success(new RenderTexture());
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

            Result<GpuTexture> created = gpu.Create(description);
            if (!created.Ok)
                return new GpuResource<HeldRenderTexture>(GpuState.Failed, default);

            _held[id] = created.Value;

            return new GpuResource<HeldRenderTexture>(
                GpuState.Ready,
                new HeldRenderTexture(description, created.Value)
            );
        }

        public void Destroy(ulong id, HeldRenderTexture value)
        {
            gpu.Destroy(value.Texture);

            // A new texture is made before the one that it replaces is destroyed.
            if (_held[id] == value.Texture)
                _held.Remove(id);
        }
    }
}
