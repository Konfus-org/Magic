using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Magic.Assets;
using Magic.Graphics;
using Magic.Threading;
using Magic.Utils;

namespace Magic.ForwardRendering;

/// <summary>
/// The textures and the render textures that materials sample, on the GPU, with their samplers.
/// </summary>
/// <remarks>
/// A texture loads on a worker at the first ask and is copied to the GPU on the render thread, level by level. Each
/// frame asks for every texture it holds, so the GPU provider keeps them. Render thread.
/// </remarks>
internal sealed class Textures(AssetManager assets, IGraphicsApi gpu)
{
    private readonly Dictionary<ulong, TextureEntry> _textures = [];

    private readonly Dictionary<ulong, (TextureDescription Description, GpuTexture Texture)> _renderTextures = [];

    private readonly ConcurrentQueue<(ulong Id, Result<Texture> Loaded)> _loaded = new();

    private readonly ConcurrentQueue<(ulong Id, Result<RenderTexture> Loaded)> _loadedRenderTextures = new();

    private readonly Dictionary<(TextureFilter, TextureWrap), GpuSampler> _samplers = [];

    /// <summary>
    /// How many textures load or wait to be copied.
    /// </summary>
    public int PendingCount { get; private set; }

    /// <summary>
    /// Takes in what loaded, copies the textures that wait, and asks for every texture held.
    /// </summary>
    public void Update(RenderGraph graph)
    {
        while (_loaded.TryDequeue(out (ulong Id, Result<Texture> Loaded) done))
        {
            _textures[done.Id] = done.Loaded.Ok
                ? Describe(done.Id, done.Loaded.Value)
                : new TextureEntry(GpuState.Failed, default, GpuTexture.None, GpuSampler.None, null);
        }

        while (_loadedRenderTextures.TryDequeue(out (ulong Id, Result<RenderTexture> Loaded) done))
        {
            RenderTexture asset = done.Loaded.Ok ? done.Loaded.Value : new RenderTexture();
            TextureDescription description = new(
                $"Render texture {done.Id}",
                Math.Max(asset.Width, 1),
                Math.Max(asset.Height, 1),
                GpuFormat.R8G8B8A8Srgb,
                TextureUsages.Sampled | TextureUsages.CopyDestination | TextureUsages.ColorTarget
            );
            _renderTextures[done.Id] = (description, GpuTexture.None);
        }

        int pending = 0;
        foreach ((ulong id, TextureEntry entry) in _textures)
        {
            if (entry.State == GpuState.Failed)
                continue;

            if (entry.State == GpuState.Loading && entry.Pixels is null)
            {
                pending++;
                continue;
            }

            Result<GpuTexture> made = gpu.GetTexture(entry.Description);
            // Written through a reference, which does not end the loop over the dictionary.
            ref TextureEntry held = ref CollectionsMarshal.GetValueRefOrNullRef(_textures, id);
            if (!made.Ok)
            {
                held = entry with { State = GpuState.Failed };
                continue;
            }

            if (entry.Pixels is { } pixels && !Copy(graph, made.Value, pixels))
            {
                pending++;
                continue;
            }

            held = entry with { State = GpuState.Ready, Texture = made.Value, Pixels = null };
        }

        foreach ((ulong id, (TextureDescription description, GpuTexture _)) in _renderTextures)
        {
            if (description.Name is null)
                continue;

            Result<GpuTexture> made = gpu.GetTexture(description);
            CollectionsMarshal.GetValueRefOrNullRef(_renderTextures, id) = (
                description,
                made.Ok ? made.Value : GpuTexture.None
            );
        }

        PendingCount = pending;
    }

    /// <summary>
    /// The texture that <paramref name="param"/> samples, with its sampler, or whether it loads or failed; the first
    /// ask starts to load it.
    /// </summary>
    public GpuState Get(MaterialParam param, out uint texture, out uint sampler)
    {
        texture = 0;
        sampler = 0;
        if (param.RenderTexture != Handle<RenderTexture>.None)
        {
            if (!_renderTextures.TryGetValue(param.RenderTexture.Id, out (TextureDescription, GpuTexture Texture) made))
            {
                _renderTextures[param.RenderTexture.Id] = (default, GpuTexture.None);
                LoadRenderTextureAsync(param.RenderTexture).FireAndForget();

                return GpuState.Loading;
            }

            if (made.Texture.IsNone)
                return GpuState.Loading;

            texture = made.Texture.Id;
            sampler = GetSampler(TextureFilter.Linear, TextureWrap.Clamp).Id;

            return GpuState.Ready;
        }

        if (!_textures.TryGetValue(param.Texture.Id, out TextureEntry entry))
        {
            _textures[param.Texture.Id] = new TextureEntry(
                GpuState.Loading,
                default,
                GpuTexture.None,
                GpuSampler.None,
                null
            );
            LoadAsync(param.Texture).FireAndForget();

            return GpuState.Loading;
        }

        texture = entry.Texture.Id;
        sampler = entry.Sampler.Id;

        return entry.State;
    }

    /// <summary>
    /// The texture that a camera draws into for <paramref name="renderTexture"/>, and its size, or none while it loads.
    /// </summary>
    public (GpuTexture Texture, TextureDescription Description) GetRenderTarget(Handle<RenderTexture> renderTexture)
    {
        if (
            _renderTextures.TryGetValue(renderTexture.Id, out (TextureDescription Description, GpuTexture Texture) made)
        )
            return (made.Texture, made.Description);

        _renderTextures[renderTexture.Id] = (default, GpuTexture.None);
        LoadRenderTextureAsync(renderTexture).FireAndForget();

        return (GpuTexture.None, default);
    }

    public GpuSampler GetSampler(TextureFilter filter, TextureWrap wrap)
    {
        if (_samplers.TryGetValue((filter, wrap), out GpuSampler sampler))
            return sampler;

        Result<GpuSampler> made = gpu.GetSampler(
            new SamplerDescription
            {
                Filter = filter,
                Wrap = wrap,
                MipFilter = filter,
                Anisotropy = filter == TextureFilter.Linear ? 16 : 1,
            }
        );
        sampler = made.Ok ? made.Value : GpuSampler.None;
        _samplers[(filter, wrap)] = sampler;

        return sampler;
    }

    private static bool Copy(RenderGraph graph, GpuTexture texture, Texture pixels)
    {
        for (int level = 0; level < pixels.Levels.Length; level++)
        {
            TextureLevel at = pixels.Levels[level];
            if (!graph.Upload(texture, pixels.Pixels.Span.Slice(at.Offset, at.Size), level))
                return false;
        }

        return true;
    }

    private TextureEntry Describe(ulong id, Texture texture)
    {
        GpuFormat format = texture.Format switch
        {
            TextureFormat.Rgba8Srgb => GpuFormat.R8G8B8A8Srgb,
            TextureFormat.Bc7Unorm => GpuFormat.Bc7Unorm,
            TextureFormat.Bc7Srgb => GpuFormat.Bc7Srgb,
            TextureFormat.Rgba8Unorm => GpuFormat.R8G8B8A8Unorm,
            _ => GpuFormat.R8G8B8A8Unorm,
        };
        TextureDescription description = new(
            $"Texture {id}",
            texture.Width,
            texture.Height,
            format,
            TextureUsages.Sampled | TextureUsages.CopyDestination,
            texture.Levels.Length
        );

        return new TextureEntry(
            GpuState.Loading,
            description,
            GpuTexture.None,
            GetSampler(texture.Filter, texture.Wrap),
            texture
        );
    }

    private async Task LoadAsync(Handle<Texture> texture) =>
        _loaded.Enqueue(
            (texture.Id, await assets.LoadAsync(texture, null, CancellationToken.None).ConfigureAwait(false))
        );

    private async Task LoadRenderTextureAsync(Handle<RenderTexture> texture) =>
        _loadedRenderTextures.Enqueue(
            (texture.Id, await assets.LoadAsync(texture, null, CancellationToken.None).ConfigureAwait(false))
        );

    /// <summary>
    /// A texture: whether it is on the GPU, how it is made, its handles, and its pixels while they wait to be copied.
    /// </summary>
    private readonly record struct TextureEntry(
        GpuState State,
        TextureDescription Description,
        GpuTexture Texture,
        GpuSampler Sampler,
        Texture? Pixels
    );
}
