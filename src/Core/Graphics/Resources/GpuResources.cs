using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Magic.CommandLine;
using Magic.Graphics.Api;
using Magic.Graphics.Graph;
using Magic.Graphics.Shaders;
using Magic.Graphics.Steps;
using Magic.Graphics.Views;
using Magic.Threading;
using Magic.Utils;

namespace Magic.Graphics.Resources;

/// <summary>
/// The resources of the GPU: each texture and buffer by name, made on the first ask and destroyed when no frame asks
/// for it, each sampler by its description, made on the first ask and kept until the GPU provider shuts down, and each
/// upload into them.
/// </summary>
/// <remarks>
/// Gems and Core's steps ask it for what they use, in each frame that uses it, and upload through it. It makes and
/// destroys the resources through the <see cref="IGraphicsApi"/> of the GPU provider, and keeps what each one got.
/// Call members on the render thread, unless a member says otherwise.
/// </remarks>
public sealed class GpuResources(IGraphicsApi api, Threads threads, RenderGraph graph)
{
    /// <summary>
    /// The frames in a row that a copy of an asset on the GPU, such as a model, a texture or a material's row, can go
    /// unasked for before it unloads.
    /// </summary>
    /// <remarks>
    /// It is long, so that an asset that leaves the view for a moment does not load again. What asks for an asset
    /// counts the frames in which it could ask.
    /// </remarks>
    public const int AssetUnusedFrames = 600;

    // The frames in a row that a named resource can go unasked for before it is destroyed. They are the frames in
    // which each step could ask.
    private const int UnusedFrames = 3;

    // The named textures and buffers, each with the frame that last asked for it, as a count of the frames in which
    // each step could ask.
    private readonly Dictionary<string, Named<TextureDescription, GpuTexture>> _textures = [];

    private readonly Dictionary<string, Named<BufferDescription, GpuBuffer>> _buffers = [];

    // The samplers by description. A sampler lives until the provider shuts down.
    private readonly Dictionary<SamplerDescription, GpuSampler> _samplers = [];

    // What was uploaded into each named buffer and texture, by the id of its handle.
    private readonly Dictionary<uint, Uploads> _bufferUploads = [];

    private readonly Dictionary<uint, Uploads> _textureUploads = [];

    // Held while a resource is made or destroyed, which adds or removes its uploads, and while the query reads the
    // uploads, which can be on a different thread. The render thread changes the counts of a resource without it,
    // because each upload changes them. So the query can read a count of one frame beside a count of the next.
    private readonly Lock _made = new();

    // The count of the frames presented, which is the name of the frame that records now.
    private ulong _frame;

    // The count of the frames presented in which each step could ask for what it keeps.
    private ulong _askFrame;

    // The uploads of the frame that records now and of the frame before it: their count and their bytes.
    private (int Count, long Bytes) _staged;

    private (int Count, long Bytes) _stagedBefore;

    /// <inheritdoc cref="IGraphicsApi.WindowTarget"/>
    public GpuTexture WindowTarget => api.WindowTarget;

    public TextureDescription GetDescription(GpuTexture texture) => api.GetDescription(texture);

    /// <summary>
    /// Gets the texture of the frame's view under the description's name, made on the first ask.
    /// </summary>
    /// <remarks>
    /// <para>
    /// While the description stays the same, each ask gives the same texture, so its contents carry from frame to
    /// frame. A changed description makes a new texture and destroys the old one. A texture that no frame asked for in
    /// a few frames is destroyed. Ask in each frame that uses it. The heap id is known at once, to write into
    /// constants. Each view of the frame has its own texture under the name
    /// (<see cref="RenderFrame.ForAllViews"/>).
    /// </para>
    /// <para>
    /// When the texture was not made, the ask gives no texture and tells <paramref name="frame"/> that the gem of the
    /// step lacks a resource. A later ask of the step still keeps what it asks for. So a step makes its asks, reads
    /// <see cref="RenderFrame.LacksResource"/> one time, and returns when it is true.
    /// </para>
    /// </remarks>
    public GpuTexture GetTexture(in RenderFrame frame, in TextureDescription description) =>
        Take(frame, GetTexture(description, frame.View));

    /// <summary>
    /// Gets the transient texture of the frame's view under the description's name: a texture that lives inside the
    /// frame. A failure is told as <see cref="GetTexture(in RenderFrame, in TextureDescription)"/> tells it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Its contents do not carry from frame to frame, so each frame's first pass that uses it writes it, or draws into
    /// it with <see cref="TargetLoad.Clear"/> or <see cref="TargetLoad.Discard"/>. Its memory is shared with other
    /// transient textures whose passes do not overlap with its own, so a texture that a later frame reads, such as a
    /// history, is a <see cref="GetTexture(in RenderFrame, in TextureDescription)"/> texture.
    /// </para>
    /// <para>
    /// The heap id is known at once, to write into constants. It can differ from frame to frame, so ask in each frame
    /// that uses it. Each pass that reads or writes it must declare the use, as its lifetime comes from those uses.
    /// </para>
    /// </remarks>
    public GpuTexture GetTransientTexture(in RenderFrame frame, in TextureDescription description) =>
        Take(frame, GetTransientTexture(description, frame.View));

    /// <summary>
    /// Gets the buffer of the frame's view under the description's name. It is kept, and a failure is told, as
    /// <see cref="GetTexture(in RenderFrame, in TextureDescription)"/> does for a texture.
    /// </summary>
    /// <remarks>
    /// When only the size changes, the new buffer gets as much of the old contents as fits, before the frame's passes.
    /// </remarks>
    public GpuBuffer GetBuffer(in RenderFrame frame, in BufferDescription description) =>
        Take(frame, GetBuffer(description, frame.View));

    /// <summary>
    /// Gets the sampler for <paramref name="description"/>: the same one for each ask with the same description, in
    /// each view. It lives until the GPU provider shuts down. A failure is told, as
    /// <see cref="GetTexture(in RenderFrame, in TextureDescription)"/> does for a texture.
    /// </summary>
    public GpuSampler GetSampler(in RenderFrame frame, in SamplerDescription description) =>
        Take(frame, GetSampler(description));

    /// <summary>
    /// Gets the buffer <paramref name="name"/> of the frame's view with <paramref name="constants"/> in it: the
    /// constants of a pass.
    /// </summary>
    /// <returns>No buffer on a failure, as <see cref="GetTexture(in RenderFrame, in TextureDescription)"/>.</returns>
    public GpuBuffer GetConstants<T>(in RenderFrame frame, string name, in T constants)
        where T : unmanaged
    {
        GpuBuffer buffer = GetBuffer(frame, new BufferDescription(name, Unsafe.SizeOf<T>()));

        return Upload(buffer, new ReadOnlySpan<T>(in constants)) ? buffer : default;
    }

    /// <summary>
    /// Gets the buffer <paramref name="name"/> of the frame's view with <paramref name="rows"/> in it. The buffer
    /// grows to hold them. No rows give no buffer.
    /// </summary>
    /// <returns>No buffer on a failure, as <see cref="GetTexture(in RenderFrame, in TextureDescription)"/>.</returns>
    public GpuBuffer GetRows<T>(in RenderFrame frame, string name, ReadOnlySpan<T> rows)
        where T : unmanaged
    {
        if (rows.IsEmpty)
            return default;

        long bytes = (long)rows.Length * Unsafe.SizeOf<T>();
        GpuBuffer buffer = GetBuffer(frame, BufferDescription.CreateGrowing(name, bytes));

        return Upload(buffer, rows) ? buffer : default;
    }

    /// <summary>
    /// Gets the state of all <paramref name="shaders"/>: failed if any failed, loading while any loads, else ready.
    /// </summary>
    /// <remarks>
    /// Each is asked, so the first ask starts all of their builds.
    /// </remarks>
    public GpuState GetState(params ReadOnlySpan<ShaderEntry> shaders)
    {
        GpuState all = GpuState.Ready;
        foreach (ShaderEntry shader in shaders)
        {
            GpuState state = api.GetState(shader);
            if (state == GpuState.Failed)
                all = GpuState.Failed;
            else if (state == GpuState.Loading && all == GpuState.Ready)
                all = GpuState.Loading;
        }

        return all;
    }

    /// <summary>
    /// Whether each of <paramref name="shaders"/> is built, so that a step can record the passes that run them. When
    /// one of them failed, it tells <paramref name="frame"/> that the gem lacks a shader.
    /// </summary>
    /// <remarks>
    /// A step asks it first, and returns for this frame when the answer is false. The first ask starts the builds.
    /// While a shader builds, it tells nothing. A step that must tell a shader that builds from one that failed asks
    /// <see cref="GetState"/>.
    /// </remarks>
    public bool IsReady(in RenderFrame frame, params ReadOnlySpan<ShaderEntry> shaders)
    {
        GpuState state = GetState(shaders);
        if (state == GpuState.Failed)
            frame.FailShader();

        return state == GpuState.Ready;
    }

    /// <inheritdoc cref="IGraphicsApi.ReadBackAsync"/>
    public Task<Result<ReadOnlyMemory<byte>>> ReadBackAsync(
        GpuBuffer buffer,
        long offset,
        int bytes,
        CancellationToken cancel
    ) => api.ReadBackAsync(buffer, offset, bytes, cancel);

    /// <summary>
    /// Copies <paramref name="rows"/> into <paramref name="to"/> at <paramref name="offset"/> bytes, through the
    /// frame's upload ring.
    /// </summary>
    /// <returns>
    /// False when the ring has no room. Then nothing is copied, and the caller keeps the rows as not sent.
    /// </returns>
    public bool Upload<T>(GpuBuffer to, ReadOnlySpan<T> rows, ulong offset = 0)
        where T : unmanaged
    {
        Span<T> into = Upload<T>(to, rows.Length, offset);
        if (into.Length < rows.Length)
            return false;

        rows.CopyTo(into);

        return true;
    }

    /// <summary>
    /// Gets <paramref name="rows"/> rows of the upload ring to write, copied into <paramref name="to"/> at
    /// <paramref name="offset"/> bytes.
    /// </summary>
    /// <remarks>
    /// Write them before the frame is presented. Zero rows record nothing. When the ring has no room, it gives an empty
    /// span and tells the frame (<see cref="RenderFrame.LacksResource"/>), and the caller keeps the rows as not sent.
    /// A buffer that was not made gets nothing: its ask told the frame.
    /// </remarks>
    public Span<T> Upload<T>(GpuBuffer to, int rows, ulong offset = 0)
        where T : unmanaged => Upload<T>(to, rows, offset, false);

    /// <summary>
    /// Copies <paramref name="pixels"/>, a whole level of the first layer tightly packed, into <paramref name="to"/>'s
    /// <paramref name="level"/>.
    /// </summary>
    /// <remarks>
    /// It stages as <see cref="Upload{T}(GpuBuffer, ReadOnlySpan{T}, ulong)"/> does.
    /// </remarks>
    /// <returns>
    /// False when the ring has no room. Then nothing is copied, and the caller keeps the pixels as not sent.
    /// </returns>
    public bool Upload(GpuTexture to, ReadOnlySpan<byte> pixels, int level = 0) => Upload(to, pixels, level, false);

    /// <summary>
    /// Whether an upload went into <paramref name="texture"/> since it was made. A texture that was made again has
    /// none, so its owner uploads its contents again.
    /// </summary>
    public bool IsUploaded(GpuTexture texture) =>
        _textureUploads.TryGetValue(texture.Id, out Uploads uploads) && uploads.Bytes > 0;

    /// <summary>
    /// Whether an upload went into <paramref name="buffer"/> since it was made. A buffer that was made again, after
    /// frames that did not ask for it, has none, so its owner uploads its contents again.
    /// </summary>
    /// <remarks>
    /// A buffer that only changed its size keeps its contents and its uploads
    /// (<see cref="GetBuffer(in RenderFrame, in BufferDescription)"/>).
    /// </remarks>
    public bool IsUploaded(GpuBuffer buffer) =>
        _bufferUploads.TryGetValue(buffer.Id, out Uploads uploads) && uploads.Bytes > 0;

    /// <summary>
    /// Tells how many bytes of <paramref name="pool"/> hold content, for <c>query resources</c>. A pool, such as the
    /// vertices of the meshes, keeps its buffer while a part of it is in use, so the size of the buffer does not show
    /// what unloaded.
    /// </summary>
    public void ReportUse(GpuBuffer pool, long usedBytes)
    {
        ref Uploads into = ref CollectionsMarshal.GetValueRefOrNullRef(_bufferUploads, pool.Id);
        if (Unsafe.IsNullRef(ref into) || into.UsedBytes == usedBytes)
            return;

        into = into with { UsedBytes = usedBytes };
    }

    /// <summary>
    /// What Core keeps on the GPU, as <c>query resources</c> prints it: the count of the named textures, buffers and
    /// samplers, the uploads of the last frame, and for each resource that got an upload, the bytes of all of them, the
    /// bytes in the last frame, and for a pool the bytes of it that are in use.
    /// </summary>
    [ConsoleQuery(
        "resources",
        "Prints the count of the GPU's named resources, the last frame's uploads, and the bytes that each resource got"
    )]
    internal JsonObject Describe()
    {
        JsonObject uploads = [];
        lock (_made)
        {
            Add(uploads, _bufferUploads);
            Add(uploads, _textureUploads);

            return new JsonObject
            {
                ["textures"] = _textureUploads.Count,
                ["buffers"] = _bufferUploads.Count,
                ["samplers"] = _samplers.Count,
                ["frameUploads"] = _stagedBefore.Count,
                ["frameUploadBytes"] = _stagedBefore.Bytes,
                ["uploads"] = uploads,
            };
        }

        void Add(JsonObject into, Dictionary<uint, Uploads> from)
        {
            foreach (Uploads got in from.Values)
            {
                if (got.Bytes == 0)
                    continue;

                JsonObject resource = new()
                {
                    ["bytes"] = got.Bytes,
                    ["frameBytes"] = got.Frame + 1 == _frame ? got.FrameBytes : 0,
                };
                if (got.UsedBytes >= 0)
                    resource["usedBytes"] = got.UsedBytes;

                into[got.Name] = resource;
            }
        }
    }

    // The asks that tell no frame, for what has no step and for a part of the world that fails alone: the textures of
    // the world, the image table of the render graph and the failure banner.
    internal Result<GpuTexture> GetTexture(in TextureDescription description, int view = 0)
    {
        string name = ViewNames.Get(description.Name, view);

        return GetNamed(
            _textures,
            name,
            description with
            {
                Name = name,
            },
            static (resources, made) => resources.Create(made),
            static (resources, texture) => resources.Destroy(texture)
        );
    }

    internal Result<GpuTexture> GetTransientTexture(in TextureDescription description, int view) =>
        api.GetTransientTexture(description with { Name = ViewNames.Get(description.Name, view) });

    internal Result<GpuBuffer> GetBuffer(in BufferDescription asked, int view = 0)
    {
        BufferDescription description = asked with { Name = ViewNames.Get(asked.Name, view) };
        ref Named<BufferDescription, GpuBuffer> old = ref CollectionsMarshal.GetValueRefOrNullRef(
            _buffers,
            description.Name
        );
        bool isResized =
            !Unsafe.IsNullRef(ref old)
            && old.Description.Bytes != description.Bytes
            && old.Description with { Bytes = description.Bytes } == description;
        if (isResized)
            return Resize(ref old, description);

        return GetNamed(
            _buffers,
            description.Name,
            description,
            static (resources, made) => resources.Create(made),
            static (resources, buffer) => resources.Destroy(buffer)
        );
    }

    internal Result<GpuSampler> GetSampler(in SamplerDescription description)
    {
        ThrowIfNotOnRender();
        if (_samplers.TryGetValue(description, out GpuSampler kept))
            return Result.Success(kept);

        Result<GpuSampler> created = api.CreateSampler(description);
        if (!created.Ok)
            return Result.Failure($"the sampler was not made: {created.Error}");

        _samplers[description] = created.Value;

        return created;
    }

    // Gets room in the frame's upload ring for bytes that go into the buffer. The caller records the copy.
    internal GpuUpload Stage(GpuBuffer to, int bytes) => Stage(_bufferUploads, to.Id, bytes, false);

    // The uploads, with the choice that a stream of the world makes: with isAlone, a dropped upload is told and does
    // not stop the step that runs. The world's textures and meshes keep what was not sent and send it in a later frame,
    // so the rest of the world is drawn without them.
    internal Span<T> Upload<T>(GpuBuffer to, int rows, ulong offset, bool isAlone)
        where T : unmanaged
    {
        if (rows == 0 || to.IsNone)
            return [];

        int bytes = rows * Unsafe.SizeOf<T>();
        GpuUpload upload = Stage(_bufferUploads, to.Id, bytes, isAlone);
        if (upload.Buffer.IsNone)
            return [];

        graph.Copy(upload, to, offset, bytes);

        return MemoryMarshal.Cast<byte, T>(upload.Bytes[..bytes]);
    }

    internal bool Upload(GpuTexture to, ReadOnlySpan<byte> pixels, int level, bool isAlone)
    {
        GpuUpload upload = Stage(_textureUploads, to.Id, pixels.Length, isAlone);
        if (upload.Buffer.IsNone)
            return false;

        pixels.CopyTo(upload.Bytes);
        graph.Copy(upload, to, level);

        return true;
    }

    /// <summary>
    /// Presents the frame's passes, and then destroys each named resource that no frame asked for in a few frames.
    /// </summary>
    /// <remarks>
    /// A frame that left out a step that threw does not count. That step runs again after its pause, and so does each
    /// step that takes what it makes. What they keep across frames, such as the pools of the world, must then hold
    /// what they sent.
    /// </remarks>
    internal void Present(in GpuCommands commands)
    {
        api.Present(commands);
        _stagedBefore = _staged;
        _staged = default;
        _frame++;
        if (graph.RenderSteps.HasPausedStep)
            return;

        DestroyUnasked(_textures, static (resources, texture) => resources.Destroy(texture));
        DestroyUnasked(_buffers, static (resources, buffer) => resources.Destroy(buffer));
        _askFrame++;
    }

    // Gives what an ask made, or tells the frame why its step lacks it.
    private static T Take<T>(in RenderFrame frame, Result<T> made)
        where T : struct
    {
        if (made.Ok)
            return made.Value;

        frame.FailAsk(made.Error);

        return default;
    }

    // The copy runs before this frame's passes. The provider destroys the old buffer after the frame runs.
    private Result<GpuBuffer> Resize(ref Named<BufferDescription, GpuBuffer> named, in BufferDescription description)
    {
        ThrowIfNotOnRender();
        Result<GpuBuffer> created = Create(description);
        if (!created.Ok)
            return Result.Failure($"the {description.Name} was not made: {created.Error}");

        api.Copy(named.Made, created.Value, Math.Min(named.Description.Bytes, description.Bytes));
        // The new buffer holds what the old one got, so its uploads carry over.
        _bufferUploads[created.Value.Id] = _bufferUploads[named.Made.Id];
        Destroy(named.Made);
        named = new Named<BufferDescription, GpuBuffer>(description, created.Value, _askFrame);

        return created;
    }

    // Makes the resource on the first ask or when its description changes, and marks it as asked for this frame.
    private Result<T> GetNamed<TDescription, T>(
        Dictionary<string, Named<TDescription, T>> named,
        string name,
        TDescription description,
        Func<GpuResources, TDescription, Result<T>> create,
        Action<GpuResources, T> destroy
    )
        where TDescription : struct, IEquatable<TDescription>
    {
        ThrowIfNotOnRender();
        ref Named<TDescription, T> old = ref CollectionsMarshal.GetValueRefOrNullRef(named, name);
        if (!Unsafe.IsNullRef(ref old))
        {
            if (old.Description.Equals(description))
            {
                old.Asked = _askFrame;

                return Result.Success(old.Made);
            }

            destroy(this, old.Made);
            named.Remove(name);
        }

        Result<T> created = create(this, description);
        if (!created.Ok)
            return Result.Failure($"the {name} was not made: {created.Error}");

        named[name] = new Named<TDescription, T>(description, created.Value, _askFrame);

        return created;
    }

    private void DestroyUnasked<TDescription, T>(
        Dictionary<string, Named<TDescription, T>> named,
        Action<GpuResources, T> destroy
    )
    {
        foreach ((string name, Named<TDescription, T> entry) in named)
        {
            if (_askFrame - entry.Asked < UnusedFrames)
                continue;

            destroy(this, entry.Made);
            named.Remove(name);
        }
    }

    private Result<GpuTexture> Create(TextureDescription description)
    {
        Result<GpuTexture> created = api.CreateTexture(description);
        if (created.Ok)
        {
            lock (_made)
            {
                _textureUploads[created.Value.Id] = new Uploads(description.Name);
            }
        }

        return created;
    }

    private Result<GpuBuffer> Create(BufferDescription description)
    {
        Result<GpuBuffer> created = api.CreateBuffer(description);
        if (created.Ok)
        {
            lock (_made)
            {
                _bufferUploads[created.Value.Id] = new Uploads(description.Name);
            }
        }

        return created;
    }

    private void Destroy(GpuTexture texture)
    {
        api.Destroy(texture);
        lock (_made)
        {
            _textureUploads.Remove(texture.Id);
        }
    }

    private void Destroy(GpuBuffer buffer)
    {
        api.Destroy(buffer);
        lock (_made)
        {
            _bufferUploads.Remove(buffer.Id);
        }
    }

    // Gets room in the frame's upload ring, and adds the bytes to what the resource got. A resource without a name
    // here, such as a transient texture, is not counted by name.
    private GpuUpload Stage(Dictionary<uint, Uploads> uploads, uint id, int bytes, bool isAlone)
    {
        GpuUpload upload = api.BeginUpload(bytes);
        if (upload.Buffer.IsNone)
        {
            graph.RenderSteps.FailUpload(isAlone);

            return upload;
        }

        _staged = (_staged.Count + 1, _staged.Bytes + bytes);
        ref Uploads into = ref CollectionsMarshal.GetValueRefOrNullRef(uploads, id);
        if (Unsafe.IsNullRef(ref into))
            return upload;

        if (into.Frame != _frame)
            into = into with { Frame = _frame, FrameBytes = 0 };

        into = into with { Bytes = into.Bytes + bytes, FrameBytes = into.FrameBytes + bytes };

        return upload;
    }

    private void ThrowIfNotOnRender()
    {
        if (!threads.IsCurrent(EngineThread.Render))
            throw new InvalidOperationException("The GPU's resources are the render thread's.");
    }

    /// <summary>
    /// A named resource, the description it was made to, and the frame that last asked for it, as a count of the
    /// frames in which each step could ask.
    /// </summary>
    private record struct Named<TDescription, T>(TDescription Description, T Made, ulong Asked);

    /// <summary>
    /// What a named resource got since it was made: the bytes of all its uploads, the bytes of those of the last
    /// frame that uploaded into it, and for a pool the bytes of it that are in use, else -1.
    /// </summary>
    private readonly record struct Uploads(
        string Name,
        long Bytes = 0,
        ulong Frame = 0,
        long FrameBytes = 0,
        long UsedBytes = -1
    );
}
