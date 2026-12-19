using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Magic.Graphics.Api;
using Magic.Media;
using Magic.Threading;
using Magic.Utils;

namespace Magic.Graphics.Resources;

/// <summary>
/// The textures and the render textures that materials sample, on the GPU, with their samplers.
/// </summary>
/// <remarks>
/// A texture loads on a worker at the first ask and is copied to the GPU on the render thread, level by level. Each
/// frame asks for every texture it holds, so <see cref="GpuResources"/> keeps them. A texture that nothing asked for
/// in <see cref="GpuResources.AssetUnusedSec"/> seconds unloads. Render thread.
/// </remarks>
internal sealed class GpuTextures(Assets assets, GpuResources gpu)
{
    private readonly Dictionary<ulong, TextureEntry> _textures = [];

    private readonly Dictionary<
        ulong,
        (TextureDescription Description, GpuTexture Texture, double AskedSec)
    > _renderTextures = [];

    private readonly ConcurrentQueue<(ulong Id, Result<Texture> Loaded)> _loaded = new();

    private readonly ConcurrentQueue<(ulong Id, Result<RenderTexture> Loaded)> _loadedRenderTextures = new();

    private readonly List<ulong> _unused = [];

    // The time of the last call of Update, as RenderFrame.AppSec: the time of each ask until the next call.
    private double _nowSec;

    /// <summary>
    /// How many textures load or wait to be copied.
    /// </summary>
    public int PendingCount { get; private set; }

    /// <summary>
    /// Counts the changes of what <see cref="Get"/> gives: a texture that comes to the GPU or fails, and a render
    /// texture that gets its texture.
    /// </summary>
    public int Version { get; private set; }

    /// <summary>
    /// Takes in what loaded, unloads each texture that nothing asked for since <paramref name="keepSinceSec"/>,
    /// copies the textures that wait, and asks for every texture held. <paramref name="nowSec"/> is the time of the
    /// frame's asks.
    /// </summary>
    public void Update(double nowSec, double keepSinceSec)
    {
        _nowSec = nowSec;
        while (_loaded.TryDequeue(out (ulong Id, Result<Texture> Loaded) done))
        {
            if (!done.Loaded.Ok)
                Version++;

            _textures[done.Id] = done.Loaded.Ok
                ? Describe(done.Id, done.Loaded.Value)
                : new TextureEntry(GpuState.Failed, default, GpuTexture.None, GpuSampler.None, null, _nowSec);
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
            _renderTextures[done.Id] = (description, GpuTexture.None, _nowSec);
        }

        UnloadUnused(keepSinceSec);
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
                Version++;
                continue;
            }

            if (entry.Pixels is { } pixels && !Copy(made.Value, pixels))
            {
                pending++;
                continue;
            }

            if (entry.State != GpuState.Ready || entry.Texture != made.Value)
                Version++;

            held = entry with { State = GpuState.Ready, Texture = made.Value, Pixels = null };
        }

        foreach ((ulong id, (TextureDescription description, GpuTexture held, double askedSec)) in _renderTextures)
        {
            if (description.Name is null)
                continue;

            Result<GpuTexture> made = gpu.GetTexture(description);
            GpuTexture texture = made.Ok ? made.Value : GpuTexture.None;
            if (texture != held)
                Version++;

            CollectionsMarshal.GetValueRefOrNullRef(_renderTextures, id) = (description, texture, askedSec);
        }

        PendingCount = pending;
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
        if (param.RenderTexture != Handle<RenderTexture>.None)
        {
            GpuTexture target = GetRenderTarget(param.RenderTexture).Texture;
            if (target.IsNone)
                return GpuState.Loading;

            texture = target.Id;
            sampler = GetSampler(TextureFilter.Linear, TextureWrap.Clamp).Id;

            return GpuState.Ready;
        }

        ref TextureEntry entry = ref CollectionsMarshal.GetValueRefOrAddDefault(
            _textures,
            param.Texture.Id,
            out bool exists
        );
        if (!exists)
        {
            entry = new TextureEntry(GpuState.Loading, default, GpuTexture.None, GpuSampler.None, null, _nowSec);
            LoadAsync(param.Texture).FireAndForget();

            return GpuState.Loading;
        }

        entry = entry with { AskedSec = _nowSec };
        texture = entry.Texture.Id;
        sampler = entry.Sampler.Id;

        return entry.State;
    }

    /// <summary>
    /// The texture that a camera draws into for <paramref name="renderTexture"/>, and its size, or none while it loads.
    /// </summary>
    public (GpuTexture Texture, TextureDescription Description) GetRenderTarget(Handle<RenderTexture> renderTexture)
    {
        ref (TextureDescription Description, GpuTexture Texture, double AskedSec) made =
            ref CollectionsMarshal.GetValueRefOrAddDefault(_renderTextures, renderTexture.Id, out bool exists);
        if (!exists)
        {
            made = (default, GpuTexture.None, _nowSec);
            LoadRenderTextureAsync(renderTexture).FireAndForget();
        }

        made.AskedSec = _nowSec;

        return (made.Texture, made.Description);
    }

    private GpuSampler GetSampler(TextureFilter filter, TextureWrap wrap)
    {
        Result<GpuSampler> made = gpu.GetSampler(
            new SamplerDescription
            {
                Filter = filter,
                Wrap = wrap,
                MipFilter = filter,
                Anisotropy = filter == TextureFilter.Linear ? 16 : 1,
            }
        );

        return made.Ok ? made.Value : GpuSampler.None;
    }

    /// <summary>
    /// Forgets each texture that nothing asked for since <paramref name="keepSinceSec"/>. No frame then asks
    /// <see cref="GpuResources"/> for it, which destroys it. A texture that loads stays until it has loaded.
    /// </summary>
    private void UnloadUnused(double keepSinceSec)
    {
        _unused.Clear();
        foreach ((ulong id, TextureEntry entry) in _textures)
        {
            bool isLoading = entry.State == GpuState.Loading && entry.Pixels is null;
            if (!isLoading && entry.AskedSec < keepSinceSec)
                _unused.Add(id);
        }

        foreach (ulong id in _unused)
        {
            _textures.Remove(id);
        }

        _unused.Clear();
        foreach ((ulong id, (TextureDescription description, GpuTexture _, double askedSec)) in _renderTextures)
        {
            if (description.Name is not null && askedSec < keepSinceSec)
                _unused.Add(id);
        }

        foreach (ulong id in _unused)
        {
            _renderTextures.Remove(id);
        }
    }

    private bool Copy(GpuTexture texture, Texture pixels)
    {
        for (int level = 0; level < pixels.Levels.Length; level++)
        {
            TextureLevel at = pixels.Levels[level];
            if (!gpu.Upload(texture, pixels.Pixels.Span.Slice(at.Offset, at.Size), level, true))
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
            texture,
            _nowSec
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
    /// A texture: whether it is on the GPU, how it is made, its handles, its pixels while they wait to be copied, and
    /// the time of the frame that last asked for it.
    /// </summary>
    private readonly record struct TextureEntry(
        GpuState State,
        TextureDescription Description,
        GpuTexture Texture,
        GpuSampler Sampler,
        Texture? Pixels,
        double AskedSec
    );
}
