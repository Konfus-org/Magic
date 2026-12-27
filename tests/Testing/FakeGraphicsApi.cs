using Magic.Graphics.Api;
using Magic.Graphics.Shaders;
using Magic.Utils;

namespace Magic.Testing;

/// <summary>
/// A GPU in memory, so that a test needs no device.
/// </summary>
/// <remarks>
/// It gives each texture, buffer and sampler an id, keeps what a test checks, and draws nothing. A test sets what the
/// GPU answers, such as <see cref="ShaderState"/>, before the code that it tests asks.
/// </remarks>
public sealed class FakeGraphicsApi : IGraphicsApi
{
    private readonly Dictionary<GpuTexture, TextureDescription> _textures = [];

    private readonly HashSet<GpuBuffer> _buffers = [];

    private readonly List<ulong> _reloaded = [];

    private byte[] _upload = [];

    private uint _lastId;

    /// <summary>
    /// The state that each shader gives.
    /// </summary>
    public GpuState ShaderState { get; set; } = GpuState.Ready;

    /// <summary>
    /// Whether the GPU refuses each new texture and buffer, as when its memory is full.
    /// </summary>
    public bool IsFull { get; set; }

    /// <summary>
    /// Whether the staging ring has no room, so that an upload gets no bytes.
    /// </summary>
    public bool IsUploadFull { get; set; }

    /// <summary>
    /// What each readback gives, or null for bytes of zero.
    /// </summary>
    public Task<Result<ReadOnlyMemory<byte>>>? ReadBack { get; set; }

    /// <summary>
    /// The textures that were created and not destroyed.
    /// </summary>
    public IReadOnlyCollection<GpuTexture> Textures => _textures.Keys;

    /// <summary>
    /// The buffers that were created and not destroyed.
    /// </summary>
    public IReadOnlyCollection<GpuBuffer> Buffers => _buffers;

    /// <summary>
    /// The id of each asset that was reloaded, in the order of the calls.
    /// </summary>
    public IReadOnlyList<ulong> Reloaded => _reloaded;

    /// <summary>
    /// How many frames were presented.
    /// </summary>
    public int PresentCount { get; private set; }

    /// <inheritdoc/>
    public GpuTexture WindowTarget { get; } = new(uint.MaxValue);

    /// <inheritdoc/>
    public TextureDescription GetDescription(GpuTexture texture) => _textures.GetValueOrDefault(texture);

    /// <inheritdoc/>
    public Result<GpuTexture> CreateTexture(in TextureDescription description)
    {
        if (IsFull)
            return Result.Failure("the GPU is full.");

        GpuTexture texture = new(++_lastId);
        _textures[texture] = description;

        return Result.Success(texture);
    }

    /// <inheritdoc/>
    public Result<GpuBuffer> CreateBuffer(in BufferDescription description)
    {
        if (IsFull)
            return Result.Failure("the GPU is full.");

        GpuBuffer buffer = new(++_lastId);
        _buffers.Add(buffer);

        return Result.Success(buffer);
    }

    /// <inheritdoc/>
    public Result<GpuSampler> CreateSampler(in SamplerDescription description) =>
        Result.Success(new GpuSampler(++_lastId));

    /// <inheritdoc/>
    public void Destroy(GpuTexture texture) => _textures.Remove(texture);

    /// <inheritdoc/>
    public void Destroy(GpuBuffer buffer) => _buffers.Remove(buffer);

    /// <inheritdoc/>
    public void Copy(GpuBuffer from, GpuBuffer to, long bytes) { }

    /// <inheritdoc/>
    public Result<GpuTexture> TryGetTransientTexture(in TextureDescription description) => CreateTexture(description);

    /// <inheritdoc/>
    public GpuState GetState(in ShaderEntry entry) => ShaderState;

    /// <inheritdoc/>
    public void Reload(ulong id) => _reloaded.Add(id);

    /// <inheritdoc/>
    public bool IsLeftOut(in GpuPass pass) => false;

    /// <inheritdoc/>
    public GpuUpload BeginUpload(int bytes)
    {
        if (IsUploadFull)
            return default;

        if (_upload.Length < bytes)
            _upload = new byte[bytes];

        return new GpuUpload(new GpuBuffer(uint.MaxValue), 0, _upload.AsSpan(0, bytes));
    }

    /// <inheritdoc/>
    public Task<Result<ReadOnlyMemory<byte>>> ReadBackAsync(
        GpuBuffer buffer,
        long offset,
        int bytes,
        CancellationToken cancel
    ) => ReadBack ?? Task.FromResult(Result.Success<ReadOnlyMemory<byte>>(new byte[bytes]));

    /// <inheritdoc/>
    public void Present(in GpuCommands commands, Span<bool> isLeftOut) => PresentCount++;
}
