using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using Magic.Graphics.Api;
using Magic.Graphics.Shaders;
using Magic.Utils;

namespace Magic.Testing;

/// <summary>
/// A GPU in memory, so that a test needs no device.
/// </summary>
/// <remarks>
/// It gives each texture, buffer and sampler an id, keeps what a test checks, and draws nothing. It runs the uploads of
/// a presented frame, so a test can read what a buffer or a texture holds. A test sets what the GPU answers, such as
/// <see cref="ShaderState"/>, before the code that it tests asks.
/// </remarks>
public sealed class FakeGraphicsApi : IGraphicsApi
{
    // The buffer that each upload is staged in. The offset of an upload is its index in _staged.
    private static readonly GpuBuffer _staging = new(uint.MaxValue - 1);

    private readonly Dictionary<GpuTexture, TextureDescription> _textures = [];

    private readonly Dictionary<(uint Texture, int Level), byte[]> _levels = [];

    private readonly Dictionary<ResourceHandle<GpuTexture>, GpuTexture> _transients = [];

    private readonly Dictionary<GpuBuffer, byte[]> _buffers = [];

    private readonly Dictionary<GpuBuffer, string> _bufferNames = [];

    private readonly Dictionary<GpuSampler, SamplerDescription> _samplers = [];

    private readonly List<ulong> _reloaded = [];

    private readonly List<byte[]> _staged = [];

    private uint _lastId;

    /// <summary>
    /// The state that each shader gives that <see cref="ShaderStates"/> does not name.
    /// </summary>
    public GpuState ShaderState { get; set; } = GpuState.Ready;

    /// <summary>
    /// The state that a shader gives, by the name of its entry.
    /// </summary>
    public Dictionary<string, GpuState> ShaderStates { get; } = [];

    /// <summary>
    /// The names of the passes that the GPU leaves out, as it does with a pass whose pipeline builds.
    /// </summary>
    public HashSet<string> LeftOut { get; } = [];

    /// <summary>
    /// The size of the window that the frame is presented to.
    /// </summary>
    public Size Window { get; set; }

    /// <summary>
    /// Whether the GPU refuses each new texture and buffer, as when its memory is full.
    /// </summary>
    public bool IsFull { get; set; }

    /// <summary>
    /// Whether the staging ring has no room, so that an upload gets no bytes.
    /// </summary>
    public bool IsUploadFull { get; set; }

    /// <summary>
    /// What each readback gives, or null for <see cref="ReadBackBytes"/>.
    /// </summary>
    public Task<Result<ReadOnlyMemory<byte>>>? ReadBack { get; set; }

    /// <summary>
    /// The first bytes that a readback gives. The others are 0.
    /// </summary>
    public ReadOnlyMemory<byte> ReadBackBytes { get; set; }

    /// <summary>
    /// The textures that were created and not destroyed.
    /// </summary>
    public IReadOnlyCollection<GpuTexture> Textures => _textures.Keys;

    /// <summary>
    /// The buffers that were created and not destroyed.
    /// </summary>
    public IReadOnlyCollection<GpuBuffer> Buffers => _buffers.Keys;

    /// <summary>
    /// The id of each asset that was reloaded, in the order of the calls.
    /// </summary>
    public IReadOnlyList<ulong> Reloaded => _reloaded;

    /// <summary>
    /// How many frames were presented.
    /// </summary>
    public int PresentCount { get; private set; }

    /// <summary>
    /// The passes of the frame that was presented last, in the order that they run.
    /// </summary>
    public IReadOnlyList<GpuPass> Passes { get; private set; } = [];

    /// <inheritdoc/>
    public GpuTexture WindowTarget { get; } = new(uint.MaxValue);

    /// <inheritdoc/>
    public TextureDescription GetDescription(GpuTexture texture) =>
        texture == WindowTarget
            ? new TextureDescription(
                new ResourceHandle<GpuTexture>("Window"),
                Window.Width,
                Window.Height,
                GpuFormat.B8G8R8A8Srgb
            )
            : _textures.GetValueOrDefault(texture);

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
        _buffers[buffer] = new byte[description.Bytes];
        _bufferNames[buffer] = description.Name;

        return Result.Success(buffer);
    }

    /// <inheritdoc/>
    public Result<GpuSampler> CreateSampler(in SamplerDescription description)
    {
        GpuSampler sampler = new(++_lastId);
        _samplers[sampler] = description;

        return Result.Success(sampler);
    }

    /// <inheritdoc/>
    public void Destroy(GpuTexture texture) => _textures.Remove(texture);

    /// <inheritdoc/>
    public void Destroy(GpuBuffer buffer)
    {
        _buffers.Remove(buffer);
        _bufferNames.Remove(buffer);
    }

    /// <inheritdoc/>
    public void Copy(GpuBuffer from, GpuBuffer to, long bytes) =>
        _buffers[from].AsSpan(0, (int)bytes).CopyTo(_buffers[to]);

    /// <inheritdoc/>
    public Result<GpuTexture> TryGetTransientTexture(in TextureDescription description)
    {
        if (
            _transients.TryGetValue(description.Handle, out GpuTexture made)
            && _textures.GetValueOrDefault(made) == description
        )
        {
            return Result.Success(made);
        }

        Result<GpuTexture> created = CreateTexture(description);
        if (created.Ok)
            _transients[description.Handle] = created.Value;

        return created;
    }

    /// <inheritdoc/>
    public GpuState GetState(in ShaderEntry entry) => ShaderStates.GetValueOrDefault(entry.Name, ShaderState);

    /// <inheritdoc/>
    public void Reload(ulong id) => _reloaded.Add(id);

    /// <inheritdoc/>
    public bool IsLeftOut(in GpuPass pass) => LeftOut.Contains(pass.Name);

    /// <inheritdoc/>
    public GpuUpload BeginUpload(int bytes)
    {
        if (IsUploadFull)
            return default;

        byte[] upload = new byte[bytes];
        _staged.Add(upload);

        return new GpuUpload(_staging, (ulong)(_staged.Count - 1), upload);
    }

    /// <inheritdoc/>
    public Task<Result<ReadOnlyMemory<byte>>> ReadBackAsync(
        GpuBuffer buffer,
        long offset,
        int bytes,
        CancellationToken cancel
    )
    {
        if (ReadBack is { } readBack)
            return readBack;

        byte[] read = new byte[bytes];
        ReadBackBytes.Span[..Math.Min(ReadBackBytes.Length, bytes)].CopyTo(read);

        return Task.FromResult(Result.Success<ReadOnlyMemory<byte>>(read));
    }

    /// <inheritdoc/>
    public void Present(in GpuCommands commands, Span<bool> isLeftOut)
    {
        PresentCount++;

        // The render graph uses its lists again in the next frame, so the passes are copied.
        GpuPass[] passes =
        [
            .. commands
                .Passes.ToArray()
                .Select(static pass => pass with { Uses = pass.Uses.ToArray(), Commands = pass.Commands.ToArray() }),
        ];
        for (int i = 0; i < passes.Length; i++)
        {
            isLeftOut[i] = IsLeftOut(passes[i]);
            foreach (GpuCommand command in passes[i].Commands.Span)
            {
                RunUpload(command);
            }
        }

        Passes = passes;
        _staged.Clear();
    }

    /// <summary>
    /// The rows that the frames presented so far uploaded into the buffer with the heap id <paramref name="id"/>.
    /// </summary>
    public T[] GetRows<T>(uint id)
        where T : unmanaged => MemoryMarshal.Cast<byte, T>(_buffers[new GpuBuffer(id)]).ToArray();

    /// <summary>
    /// The buffer with the name, for what no constant of a pass gives.
    /// </summary>
    public GpuBuffer GetBuffer(string name) => _bufferNames.Single(buffer => buffer.Value == name).Key;

    /// <summary>
    /// The constants of a presented pass: the row of the buffer that its first constant names.
    /// </summary>
    public T GetConstants<T>(in GpuPass pass)
        where T : unmanaged => GetRows<T>(pass.Constants.X)[0];

    /// <summary>
    /// The bytes that the frames presented so far uploaded into a level of the texture.
    /// </summary>
    public byte[] GetPixels(GpuTexture texture, int level = 0) => _levels[(texture.Id, level)];

    /// <summary>
    /// The description that the sampler with the heap id <paramref name="id"/> was made with.
    /// </summary>
    public SamplerDescription GetSampler(uint id) => _samplers[new GpuSampler(id)];

    private void RunUpload(in GpuCommand command)
    {
        if (command.Id != _staging.Id)
            return;

        byte[] from = _staged[(int)command.Offset];
        if (command.Kind == GpuCommandKind.CopyBuffer)
            from.CopyTo(_buffers[new GpuBuffer(command.Id2)], (int)command.Offset2);
        else if (command.Kind == GpuCommandKind.CopyBufferToTexture)
            _levels[(command.Id2, (int)command.X)] = from;
    }
}
