using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Magic.CommandLine;
using Magic.Debugging;
using Magic.Graphics.Api;
using Magic.Graphics.Graph;
using Magic.Graphics.Shaders;
using Magic.Graphics.Steps;
using Magic.Threading;
using Magic.Utils;

namespace Magic.Graphics;

/// <summary>
/// The resources of the GPU: each texture and buffer by its handle, made on the first ask and destroyed when no
/// frame asks for it, each sampler by its description, made on the first ask and kept until the GPU provider shuts
/// down, and each upload into them.
/// </summary>
/// <remarks>
/// Core's steps ask it for what they use, in each frame that uses it, and upload through it. The gems ask the
/// <see cref="RenderGraph"/>, which asks it. It makes and destroys the resources through the
/// <see cref="IGraphicsApi"/> of the GPU provider, and keeps what each one got.
/// Call members on the render thread, unless a member says otherwise.
/// </remarks>
internal sealed class Resources(IGraphicsApi api, Threads threads, RenderGraph graph, Log log)
{
    /// <summary>
    /// The seconds that a copy of an asset on the GPU, such as a model, a texture or a material's row, can go unasked
    /// for before it unloads.
    /// </summary>
    /// <remarks>
    /// It is long, so that an asset that leaves the view for a moment does not load again. It counts seconds and not
    /// frames, so that it is as long at each frame rate: it was 600 frames, meant as about ten seconds at 60 frames a
    /// second, as the twin count of the pipelines in the GPU provider says.
    /// </remarks>
    public const double AssetUnusedSec = 10;

    // The frames in a row that a named resource can go unasked for before it is destroyed. They are the frames in
    // which each step could ask.
    private const int UnusedFrames = 3;

    // The named textures and buffers, each with the frame that last asked for it, as a count of the frames in which
    // each step could ask.
    private readonly Dictionary<ResourceHandle<GpuTexture>, Named<TextureDescription, GpuTexture>> _textures = [];

    private readonly Dictionary<ResourceHandle<GpuBuffer>, Named<BufferDescription, GpuBuffer>> _buffers = [];

    // The samplers by description. A sampler lives until the provider shuts down.
    private readonly Dictionary<SamplerDescription, GpuSampler> _samplers = [];

    // What was uploaded into each named buffer and texture, by the id of its handle.
    private readonly Dictionary<uint, Uploads> _bufferUploads = [];

    private readonly Dictionary<uint, Uploads> _textureUploads = [];

    // The histories by the handle of their resource: each texture that a step writes in one frame and reads in the
    // next.
    private readonly Dictionary<ResourceHandle<GpuTexture>, History> _histories = [];

    // What each texture that outlives its frame holds, by the id of its handle: the textures of the histories, and
    // the textures that GetKept gave.
    private readonly Dictionary<uint, Fill> _fills = [];

    // What each buffer that GetKept gave holds, by the id of its handle.
    private readonly Dictionary<uint, Fill> _bufferFills = [];

    // Whether the GPU provider left out each pass of the frame that is presented, by the index of the pass. It grows
    // to the most passes of a frame.
    private bool[] _leftOut = [];

    // What the passes of the frame in record left without all that its step makes (KeepWrites).
    private readonly HashSet<(bool IsTexture, uint Id)> _incomplete = [];

    // The frame of the last flush. What a pass wrote in a frame before it is forgotten.
    private ulong _flushFrame;

    // The frame of the last flush of each view alone, by the index of the view. It grows to the most views flushed.
    private ulong[] _viewFlushFrames = [];

    // The count of the flushes, for the query.
    private int _flushes;

    // Whether a step of the frame in record asked for a shader that is built for the first time.
    private bool _asksBuildingShader;

    // Whether the last frame that was presented waited for a shader or a pipeline that is built for the first time,
    // for the other threads.
    private bool _isBuildingShaders;

    // Set by a flush that another thread asked for. The render thread flushes before the next frame records.
    private bool _isFlushAsked;

    // Set by an unload on any thread. The render thread takes it at the next frame of the world.
    private bool _isUnloadAsked;

    // The count of the frames presented in which each step could ask for what it keeps.
    private ulong _askFrame;

    // The uploads of the frame that records now and of the frame before it: their count and their bytes.
    private (int Count, long Bytes) _staged;

    private (int Count, long Bytes) _stagedBefore;

    /// <inheritdoc cref="IGraphicsApi.WindowTarget"/>
    public GpuTexture WindowTarget => api.WindowTarget;

    /// <summary>
    /// Whether the last frame left passes out because a shader or a pipeline of them was built for the first time.
    /// </summary>
    /// <remarks>
    /// Such a frame does not show the world as it is. Any thread.
    /// </remarks>
    internal bool IsBuildingShaders => Volatile.Read(ref _isBuildingShaders);

    /// <summary>
    /// The count of the frames presented, which names the frame that records now.
    /// </summary>
    internal ulong Frame { get; private set; }

    public TextureDescription GetDescription(GpuTexture texture) => api.GetDescription(texture);

    /// <summary>
    /// Gets the transient texture of the frame's view under the description's name: a texture that lives inside the
    /// frame.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A failure is told as <see cref="GetBuffer(in RenderFrame, in BufferDescription)"/> tells it.
    /// </para>
    /// <para>
    /// Its contents do not carry from frame to frame, so each frame's first pass that uses it writes it, or draws into
    /// it with <see cref="TargetLoad.Clear"/> or <see cref="TargetLoad.Discard"/>. Its memory is shared with other
    /// transient textures whose passes do not overlap with its own, so a texture that a later frame reads, such as a
    /// history, is one that stays (<see cref="RenderGraph.GetPrevious"/>).
    /// </para>
    /// <para>
    /// The heap id is known at once, to write into constants. It can differ from frame to frame, so ask in each frame
    /// that uses it. Each pass that reads or writes it must declare the use, as its lifetime comes from those uses.
    /// </para>
    /// </remarks>
    public GpuTexture GetTransientTexture(in RenderFrame frame, in TextureDescription description) =>
        Take(frame, GetTransientTexture(description, frame.View));

    /// <summary>
    /// Gets the buffer of the frame's view under the description's name, made on the first ask.
    /// </summary>
    /// <remarks>
    /// <para>
    /// While the description stays the same, each ask gives the same buffer, so its contents carry from frame to frame.
    /// A changed description makes a new buffer and destroys the old one. When only the size changes, the new buffer
    /// gets as much of the old contents as fits, before the frame's passes. A buffer that no frame asked for in a few
    /// frames is destroyed. Ask in each frame that uses it. The heap id is known at once, to write into constants. Each
    /// view of the frame has its own buffer under the name (<see cref="RenderFrame.ForAllViews"/>).
    /// </para>
    /// <para>
    /// When the buffer was not made, the ask gives no buffer and tells <paramref name="frame"/> that the gem of the
    /// step lacks a resource. A later ask of the step still keeps what it asks for. So a step makes its asks, reads
    /// <see cref="RenderFrame.LacksResource"/> one time, and returns when it is true.
    /// </para>
    /// </remarks>
    public GpuBuffer GetBuffer(in RenderFrame frame, in BufferDescription description) =>
        Take(frame, GetBuffer(description, frame.View));

    /// <summary>
    /// Gets the sampler for <paramref name="description"/>: the same one for each ask with the same description, in
    /// each view.
    /// </summary>
    /// <remarks>
    /// It lives until the GPU provider shuts down. A failure is told, as
    /// <see cref="GetBuffer(in RenderFrame, in BufferDescription)"/> tells it.
    /// </remarks>
    public GpuSampler GetSampler(in RenderFrame frame, in SamplerDescription description) =>
        Take(frame, GetSampler(description));

    /// <summary>
    /// Gets the buffer <paramref name="id"/> of the frame's view with <paramref name="constants"/> in it: the
    /// constants of a pass.
    /// </summary>
    /// <returns>No buffer on a failure, as <see cref="GetBuffer(in RenderFrame, in BufferDescription)"/>.</returns>
    public GpuBuffer GetConstants<T>(in RenderFrame frame, ResourceHandle<GpuBuffer> id, in T constants)
        where T : unmanaged
    {
        GpuBuffer buffer = GetBuffer(frame, new BufferDescription(id, Unsafe.SizeOf<T>()));

        return Upload(buffer, new ReadOnlySpan<T>(in constants)) ? buffer : default;
    }

    /// <summary>
    /// Gets the buffer <paramref name="id"/> of the frame's view with <paramref name="rows"/> in it.
    /// </summary>
    /// <remarks>
    /// The buffer grows to hold them. No rows give no buffer.
    /// </remarks>
    /// <returns>No buffer on a failure, as <see cref="GetBuffer(in RenderFrame, in BufferDescription)"/>.</returns>
    public GpuBuffer GetRows<T>(in RenderFrame frame, ResourceHandle<GpuBuffer> id, ReadOnlySpan<T> rows)
        where T : unmanaged
    {
        if (rows.IsEmpty)
            return default;

        long bytes = (long)rows.Length * Unsafe.SizeOf<T>();
        GpuBuffer buffer = GetBuffer(frame, BufferDescription.CreateGrowing(id, bytes));

        return Upload(buffer, rows) ? buffer : default;
    }

    /// <summary>
    /// Gets the state of all <paramref name="shaders"/>: failed if any failed, else loading while any loads, else
    /// reloading while any is built again, else ready.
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
            else if (state == GpuState.Loading && all != GpuState.Failed)
                all = GpuState.Loading;
            else if (state == GpuState.Reloading && all == GpuState.Ready)
                all = GpuState.Reloading;
        }

        _asksBuildingShader |= all == GpuState.Loading;

        return all;
    }

    /// <summary>
    /// Whether each of <paramref name="shaders"/> is built, so that a step can record the passes that run them.
    /// </summary>
    /// <remarks>
    /// When one of them failed, it tells <paramref name="frame"/> that the gem lacks a shader. A step asks it first,
    /// and returns for this frame when the answer is false. The first ask starts the builds. While a shader builds, it
    /// tells nothing. A step that must tell a shader that builds from one that failed asks
    /// <see cref="GetState(ReadOnlySpan{ShaderEntry})"/>.
    /// </remarks>
    public bool IsReady(in RenderFrame frame, params ReadOnlySpan<ShaderEntry> shaders)
    {
        GpuState state = GetState(shaders);
        if (state == GpuState.Failed)
            frame.FailShader();

        return state.IsUsable;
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
    /// Whether an upload went into <paramref name="buffer"/> since it was made.
    /// </summary>
    /// <remarks>
    /// A buffer that was made again, after frames that did not ask for it, has none, so its owner uploads its contents
    /// again. A buffer that only changed its size keeps its contents and its uploads
    /// (<see cref="GetBuffer(in RenderFrame, in BufferDescription)"/>).
    /// </remarks>
    public bool IsUploaded(GpuBuffer buffer) =>
        _bufferUploads.TryGetValue(buffer.Id, out Uploads uploads) && uploads.Bytes > 0;

    /// <summary>
    /// Tells how many bytes of <paramref name="pool"/> hold content, for <c>query resources</c>.
    /// </summary>
    /// <remarks>
    /// A pool, such as the vertices of the meshes, keeps its buffer while a part of it is in use, so the size of the
    /// buffer does not show what unloaded.
    /// </remarks>
    public void ReportUse(GpuBuffer pool, long usedBytes)
    {
        ref Uploads into = ref CollectionsMarshal.GetValueRefOrNullRef(_bufferUploads, pool.Id);
        if (Unsafe.IsNullRef(ref into) || into.UsedBytes == usedBytes)
            return;

        into = into with { UsedBytes = usedBytes };
    }

    // Gives what an ask made, or tells the frame why its step lacks it.
    internal static T Take<T>(in RenderFrame frame, Result<T> made)
        where T : struct
    {
        if (made.Ok)
            return made.Value;

        frame.FailAsk(made.Error);

        return default;
    }

    /// <summary>
    /// <c>query resources</c>, which prints what <see cref="Describe"/> gives.
    /// </summary>
    /// <remarks>
    /// It reads the resources on the render thread, which alone changes them, and continues on the game thread, as the
    /// CLI expects. When the run ends, these threads stop and do not run what waits for them, so the query ends with
    /// an error at the end of <paramref name="lifetime"/>, the token of the run.
    /// </remarks>
    internal CliQuery CreateQuery(CancellationToken lifetime) =>
        new(
            "resources",
            "Prints the count of the GPU's named resources, the last frame's uploads, each one's bytes and each history",
            async (_, _) =>
            {
                try
                {
                    return await DescribeAsync().WaitAsync(lifetime).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
                {
                    log.Error("query resources has no answer: the run ended first.");

                    return null;
                }
            }
        );

    /// <summary>
    /// Builds again each shader that is built from the asset with <paramref name="id"/>, as its file changed.
    /// </summary>
    /// <remarks>
    /// What is on the GPU stays in use until the new one is ready.
    /// </remarks>
    internal void Reload(ulong id) => api.Reload(id);

    /// <summary>
    /// Makes a texture that the caller owns: no ask keeps it, and it stays until the caller gives it to
    /// <see cref="Destroy(GpuTexture)"/>.
    /// </summary>
    internal Result<GpuTexture> Create(TextureDescription description)
    {
        Result<GpuTexture> created = api.CreateTexture(description);
        if (created.Ok)
            _textureUploads[created.Value.Id] = new Uploads(description.Name);

        return created;
    }

    /// <summary>
    /// Destroys <paramref name="texture"/>, after the frames in flight are done with it.
    /// </summary>
    internal void Destroy(GpuTexture texture)
    {
        api.Destroy(texture);
        _textureUploads.Remove(texture.Id);
        _fills.Remove(texture.Id);
    }

    internal Result<GpuTexture> GetTransientTexture(in TextureDescription description, int view) =>
        api.GetTransientTexture(description with { Id = description.Id.ForView(view) });

    // The texture of this frame under the name: the one that a history keeps for the next frame, when a step asked
    // for the previous of the name, else a transient texture.
    internal Result<GpuTexture> GetFrameTexture(in TextureDescription description, int? view)
    {
        ResourceHandle<GpuTexture> id = description.Id.ForView(view ?? 0);
        if (!_histories.ContainsKey(id))
            return GetTransientTexture(description, view ?? 0);

        Result<History> history = GetHistory(description with { Id = id }, view);

        return history.Ok ? Result.Success(history.Value.Current) : Result.Failure(history.Error);
    }

    // The texture under the name, which stays, and whether it lacks what a step makes from madeFrom: it is new, no
    // pass that ran wrote it since madeFrom changed, or a flush came after the write.
    internal Result<Kept<GpuTexture>> GetKept<TFrom>(in TextureDescription description, int? view, in TFrom madeFrom)
        where TFrom : struct, IEquatable<TFrom>
    {
        TextureDescription ofView = description with { Id = description.Id.ForView(view ?? 0) };
        Result<GpuTexture> texture = GetNamed(
            _textures,
            ofView.Id,
            ofView,
            static (resources, made) => resources.Create(made),
            static (resources, texture) => resources.Destroy(texture)
        );
        if (!texture.Ok)
            return Result.Failure(texture.Error);

        bool isStale = IsStale(_fills, texture.Value.Id, ofView.Id, view, madeFrom);

        return Result.Success(new Kept<GpuTexture>(texture.Value, isStale));
    }

    // The buffer under the name, which stays, and whether it lacks what a step makes from madeFrom, as for a texture.
    internal Result<Kept<GpuBuffer>> GetKept<TFrom>(in BufferDescription description, int? view, in TFrom madeFrom)
        where TFrom : struct, IEquatable<TFrom>
    {
        Result<GpuBuffer> buffer = GetBuffer(description, view ?? 0);
        if (!buffer.Ok)
            return Result.Failure(buffer.Error);

        ResourceHandle<GpuBuffer> id = description.Id.ForView(view ?? 0);
        bool isStale = IsStale(_bufferFills, buffer.Value.Id, id, view, madeFrom);

        return Result.Success(new Kept<GpuBuffer>(buffer.Value, isStale));
    }

    // What the frame before wrote under the name, or none. The first ask makes the history, so the texture of a frame
    // is kept from that ask on.
    internal Result<GpuTexture> GetPrevious(in TextureDescription description, int? view)
    {
        Result<History> history = GetHistory(description with { Id = description.Id.ForView(view ?? 0) }, view);
        if (!history.Ok)
            return Result.Failure(history.Error);

        // The previous texture was the texture of the last frame that asked. It holds that frame's picture only when
        // that frame is the frame before, and a pass that ran wrote it there.
        GpuTexture previous = history.Value.Previous;

        return Result.Success(IsWrittenInFrameBefore(previous) ? previous : GpuTexture.None);
    }

    // The ask that tells no frame, for what has no step: the image table of the render graph and the failure banner.
    internal Result<GpuBuffer> GetBuffer(in BufferDescription asked, int view = 0)
    {
        BufferDescription description = asked with { Id = asked.Id.ForView(view) };
        ref Named<BufferDescription, GpuBuffer> old = ref CollectionsMarshal.GetValueRefOrNullRef(
            _buffers,
            description.Id
        );
        bool isResized =
            !Unsafe.IsNullRef(ref old)
            && old.Description.Bytes != description.Bytes
            && old.Description with { Bytes = description.Bytes } == description;
        if (isResized)
            return Resize(ref old, description);

        return GetNamed(
            _buffers,
            description.Id,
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

    internal bool IsLeftOut(in GpuPass pass) => api.IsLeftOut(pass);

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
        KeepUpload(_bufferFills, to.Id);

        return MemoryMarshal.Cast<byte, T>(upload.Bytes[..bytes]);
    }

    internal bool Upload(GpuTexture to, ReadOnlySpan<byte> pixels, int level, bool isAlone)
    {
        GpuUpload upload = Stage(_textureUploads, to.Id, pixels.Length, isAlone);
        if (upload.Buffer.IsNone)
            return false;

        pixels.CopyTo(upload.Bytes);
        graph.Copy(upload, to, level);
        KeepUpload(_fills, to.Id);

        return true;
    }

    /// <summary>
    /// Flushes, and asks the next frame of the world to unload each asset that the last frame did not ask for.
    /// </summary>
    /// <remarks>
    /// Any thread.
    /// </remarks>
    internal void Unload()
    {
        Flush();
        Volatile.Write(ref _isUnloadAsked, true);
    }

    /// <summary>
    /// Whether an unload was asked for since the last call.
    /// </summary>
    /// <remarks>
    /// Render thread.
    /// </remarks>
    internal bool TakeUnloadAsk() => Interlocked.Exchange(ref _isUnloadAsked, false);

    /// <summary>
    /// Forgets what the passes of the frames before drew, so that each step starts again: each ask for a previous
    /// texture gives none until a frame writes it again.
    /// </summary>
    /// <remarks>
    /// Any thread. On the render thread it holds for the asks that come after it in the frame that records. From
    /// another thread it holds from the next frame that records.
    /// </remarks>
    internal void Flush()
    {
        if (!threads.IsCurrent(EngineThread.Render))
        {
            Volatile.Write(ref _isFlushAsked, true);

            return;
        }

        _flushFrame = Frame;
        _flushes++;
    }

    /// <summary>
    /// Forgets what the passes of the frames before drew for the view <paramref name="view"/>, as <see cref="Flush()"/>
    /// does for all of them, because its index is another camera's from this frame on.
    /// </summary>
    /// <remarks>
    /// What the views share stays.
    /// </remarks>
    internal void Flush(int view)
    {
        ThrowIfNotOnRender();
        if (_viewFlushFrames.Length <= view)
            Array.Resize(ref _viewFlushFrames, Math.Max(view + 1, _viewFlushFrames.Length * 2));

        _viewFlushFrames[view] = Frame;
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
        int passes = commands.Passes.Length;
        if (_leftOut.Length < passes)
            _leftOut = new bool[Math.Max(passes, _leftOut.Length * 2)];

        Span<bool> isLeftOut = _leftOut.AsSpan(0, passes);
        isLeftOut.Clear();
        api.Present(commands, isLeftOut);
        KeepWrites(commands, isLeftOut);
        Volatile.Write(ref _isBuildingShaders, _asksBuildingShader || IsBuildingLeftOut(commands, isLeftOut));
        _asksBuildingShader = false;
        _stagedBefore = _staged;
        _staged = default;
        Frame++;
        if (Interlocked.Exchange(ref _isFlushAsked, false))
            Flush();

        if (graph.State.HasPausedStep)
            return;

        DestroyUnasked(_textures, static (resources, texture) => resources.Destroy(texture));
        DestroyUnasked(_buffers, static (resources, buffer) => resources.Destroy(buffer));
        foreach ((ResourceHandle<GpuTexture> id, History history) in _histories)
        {
            if (_askFrame - history.Asked >= UnusedFrames)
                Destroy(id, history);
        }

        _askFrame++;
    }

    // Whether what a step kept in the frame goes on in this frame: the frame is the one before, with no flush since.
    internal bool IsFrameBefore(ulong frame) => frame + 1 == Frame && frame >= _flushFrame;

    // Runs Describe on the render thread, and ends on the game thread.
    private async Task<JsonObject?> DescribeAsync()
    {
        await threads.Enter(EngineThread.Render);
        JsonObject answer = Describe();
        await threads.Enter(EngineThread.Game);

        return answer;
    }

    // What Core keeps on the GPU, as query resources prints it: the count of the named textures, buffers and samplers,
    // the uploads of the last frame, for each resource that got an upload, the bytes of all of them, the bytes in the
    // last frame, and for a pool the bytes of it that are in use, and for each history, whether the last frame wrote
    // it, so that the next frame can read it.
    private JsonObject Describe()
    {
        JsonObject uploads = [];
        JsonObject histories = [];
        JsonObject kept = [];
        Add(uploads, _bufferUploads);
        Add(uploads, _textureUploads);
        foreach (History history in _histories.Values)
        {
            // The last frame wrote one of the two, and which one depends on where the swap is.
            bool isWritten = IsWrittenInFrameBefore(history.Current) || IsWrittenInFrameBefore(history.Previous);
            histories[history.Description.Name] = new JsonObject { ["hasPrevious"] = isWritten };
        }

        foreach (Fill fill in _fills.Values)
        {
            if (fill.From is not null)
                kept[fill.Name] = new JsonObject { ["isStale"] = IsStale(fill) };
        }

        foreach (Fill fill in _bufferFills.Values)
        {
            kept[fill.Name] = new JsonObject { ["isStale"] = IsStale(fill) };
        }

        return new JsonObject
        {
            ["textures"] = _textureUploads.Count,
            ["buffers"] = _bufferUploads.Count,
            ["samplers"] = _samplers.Count,
            ["frameUploads"] = _stagedBefore.Count,
            ["frameUploadBytes"] = _stagedBefore.Bytes,
            ["uploads"] = uploads,
            ["histories"] = histories,
            ["kept"] = kept,
            ["flushes"] = _flushes,
        };

        void Add(JsonObject into, Dictionary<uint, Uploads> from)
        {
            foreach (Uploads got in from.Values)
            {
                if (got.Bytes == 0)
                    continue;

                JsonObject resource = new()
                {
                    ["bytes"] = got.Bytes,
                    ["frameBytes"] = got.Frame + 1 == Frame ? got.FrameBytes : 0,
                };
                if (got.UsedBytes >= 0)
                    resource["usedBytes"] = got.UsedBytes;

                into[got.Name] = resource;
            }
        }
    }

    // Whether a pass that ran wrote the texture of a history in the frame before, with no flush after it.
    private bool IsWrittenInFrameBefore(GpuTexture texture)
    {
        Fill fill = _fills.GetValueOrDefault(texture.Id);

        return !IsStale(fill) && fill.Written + 1 == Frame;
    }

    // Whether the resource lacks what its step makes: no pass that ran wrote it since its step last changed what it
    // is made from, a flush came after the write, or the frame of the write left out a pass that writes it or that
    // makes what such a pass reads. What an upload gave last holds over a flush: it is the step's own data, which no
    // frame before made.
    private bool IsStale(in Fill fill)
    {
        if (fill.Written is not { } written || fill.Missed >= written)
            return true;

        ulong flushed = _flushFrame;
        if (fill.View is { } view && view < _viewFlushFrames.Length)
            flushed = Math.Max(flushed, _viewFlushFrames[view]);

        return written < flushed && fill.Uploaded != written;
    }

    // Keeps this frame as the last upload into the kept resource. The copy of the upload is a pass of the frame, so
    // the frame is also the last write when the pass runs.
    private void KeepUpload(Dictionary<uint, Fill> fills, uint id)
    {
        ref Fill fill = ref CollectionsMarshal.GetValueRefOrNullRef(fills, id);
        if (!Unsafe.IsNullRef(ref fill))
            fill.Uploaded = Frame;
    }

    // Whether the kept resource with the id lacks what a step makes from madeFrom. It keeps madeFrom for the next
    // ask, and a changed one forgets the write.
    private bool IsStale<T, TFrom>(
        Dictionary<uint, Fill> fills,
        uint id,
        ResourceHandle<T> handle,
        int? view,
        in TFrom madeFrom
    )
        where T : struct
        where TFrom : struct, IEquatable<TFrom>
    {
        if (!fills.ContainsKey(id))
            fills[id] = new Fill(handle.Name, view);

        // The holder is made one time for each resource, so a frame that changes madeFrom allocates nothing.
        ref Fill fill = ref CollectionsMarshal.GetValueRefOrNullRef(fills, id);
        if (fill.From is not MadeFrom<TFrom> from)
        {
            fill = fill with
            {
                From = new MadeFrom<TFrom> { Value = madeFrom },
                Written = null,
            };
        }
        else if (!from.Value.Equals(madeFrom))
        {
            from.Value = madeFrom;
            fill.Written = null;
        }

        return IsStale(fill);
    }

    // Whether the provider left a pass out for a shader or a pipeline that is still built. The provider starts the
    // build of a pipeline when it first gets the pass, which is after the steps of the frame asked for the state.
    private bool IsBuildingLeftOut(in GpuCommands commands, ReadOnlySpan<bool> isLeftOut)
    {
        ReadOnlySpan<GpuPass> passes = commands.Passes.Span;
        for (int i = 0; i < passes.Length; i++)
        {
            if (!isLeftOut[i])
                continue;

            ref readonly GpuPass pass = ref passes[i];
            if (pass.Shader is { } shader && api.GetState(shader) == GpuState.Loading)
                return true;

            if (
                pass.DrawShaders is { } draw
                && (api.GetState(draw.Vertex) == GpuState.Loading || api.GetState(draw.Pixel) == GpuState.Loading)
            )
            {
                return true;
            }
        }

        return false;
    }

    // Keeps this frame as the last write of each resource that outlives its frame and that a pass of the frame wrote,
    // and as its last missed write when the provider left out a pass that writes it, or a pass that makes what such a
    // pass reads: a pass that ran on the picture of a pass left out wrote a picture that lacks that pass's part. So a
    // probe's face that was copied while the shaders of the lighting built is drawn again.
    private void KeepWrites(in GpuCommands commands, ReadOnlySpan<bool> isLeftOut)
    {
        if (_fills.Count + _bufferFills.Count == 0)
            return;

        _incomplete.Clear();
        ReadOnlySpan<GpuPass> passes = commands.Passes.Span;
        for (int i = 0; i < passes.Length; i++)
        {
            ReadOnlySpan<GpuUse> uses = passes[i].Uses.Span;
            bool isIncomplete = isLeftOut[i] || ReadsIncomplete(uses);
            foreach (GpuUse use in uses)
            {
                if (!use.Access.IsWrite())
                    continue;

                KeepWrite(use.IsTexture ? _fills : _bufferFills, use.Id, isIncomplete);
                if (!isIncomplete)
                    continue;

                _incomplete.Add((use.IsTexture, use.Id));
            }
        }
    }

    // Whether a pass with the uses reads what an earlier pass of the frame left incomplete.
    private bool ReadsIncomplete(ReadOnlySpan<GpuUse> uses)
    {
        if (_incomplete.Count == 0)
            return false;

        foreach (GpuUse use in uses)
        {
            if (!use.Access.IsWrite() && _incomplete.Contains((use.IsTexture, use.Id)))
                return true;
        }

        return false;
    }

    private void KeepWrite(Dictionary<uint, Fill> fills, uint id, bool isLeftOut)
    {
        ref Fill fill = ref CollectionsMarshal.GetValueRefOrNullRef(fills, id);
        if (Unsafe.IsNullRef(ref fill))
            return;

        if (isLeftOut)
            fill.Missed = Frame;
        else
            fill.Written = Frame;
    }

    // Gets the history of the description's resource, made on the first ask or when the description changes. The
    // first ask of each frame swaps its two textures, so the texture of the last frame that asked is the previous.
    private Result<History> GetHistory(in TextureDescription description, int? view)
    {
        ThrowIfNotOnRender();
        ResourceHandle<GpuTexture> id = description.Id;
        ref History kept = ref CollectionsMarshal.GetValueRefOrNullRef(_histories, id);
        if (!Unsafe.IsNullRef(ref kept) && kept.Description == description)
        {
            if (kept.Swapped != Frame)
                kept = kept with { Current = kept.Previous, Previous = kept.Current, Swapped = Frame };

            kept.Asked = _askFrame;

            return Result.Success(kept);
        }

        if (!Unsafe.IsNullRef(ref kept))
            Destroy(id, kept);

        // The two swap, so neither name says which one is the previous.
        string name = description.Name;
        Result<GpuTexture> first = Create(description with { Id = new ResourceHandle<GpuTexture>($"{name} 1") });
        Result<GpuTexture> second = first.Ok
            ? Create(description with { Id = new ResourceHandle<GpuTexture>($"{name} 2") })
            : first;
        if (!second.Ok)
        {
            if (first.Ok)
                Destroy(first.Value);

            return Result.Failure($"the {name} was not made: {second.Error}");
        }

        History made = new(description, first.Value, second.Value, Frame, _askFrame);
        _histories[id] = made;
        _fills[first.Value.Id] = new Fill(name, view);
        _fills[second.Value.Id] = new Fill(name, view);

        return Result.Success(made);
    }

    // The history is a copy, as the entry of its handle is gone before the last read of it.
    private void Destroy(ResourceHandle<GpuTexture> id, History history)
    {
        Destroy(history.Current);
        Destroy(history.Previous);
        _histories.Remove(id);
    }

    // The copy runs before this frame's passes. The provider destroys the old buffer after the frame runs.
    private Result<GpuBuffer> Resize(ref Named<BufferDescription, GpuBuffer> named, in BufferDescription description)
    {
        ThrowIfNotOnRender();
        Result<GpuBuffer> created = Create(description);
        if (!created.Ok)
            return Result.Failure($"the {description.Name} was not made: {created.Error}");

        api.Copy(named.Made, created.Value, Math.Min(named.Description.Bytes, description.Bytes));
        // The new buffer holds what the old one got, so its uploads carry over, and what it holds as a kept buffer.
        _bufferUploads[created.Value.Id] = _bufferUploads[named.Made.Id];
        if (_bufferFills.TryGetValue(named.Made.Id, out Fill fill))
            _bufferFills[created.Value.Id] = fill;

        Destroy(named.Made);
        named = new Named<BufferDescription, GpuBuffer>(description, created.Value, _askFrame);

        return created;
    }

    // Makes the resource on the first ask or when its description changes, and marks it as asked for this frame.
    private Result<T> GetNamed<TDescription, T>(
        Dictionary<ResourceHandle<T>, Named<TDescription, T>> named,
        ResourceHandle<T> id,
        TDescription description,
        Func<Resources, TDescription, Result<T>> create,
        Action<Resources, T> destroy
    )
        where TDescription : struct, IEquatable<TDescription>
        where T : struct
    {
        ThrowIfNotOnRender();
        ref Named<TDescription, T> old = ref CollectionsMarshal.GetValueRefOrNullRef(named, id);
        if (!Unsafe.IsNullRef(ref old))
        {
            if (old.Description.Equals(description))
            {
                old.Asked = _askFrame;

                return Result.Success(old.Made);
            }

            destroy(this, old.Made);
            named.Remove(id);
        }

        Result<T> created = create(this, description);
        if (!created.Ok)
            return Result.Failure($"the {id.Name} was not made: {created.Error}");

        named[id] = new Named<TDescription, T>(description, created.Value, _askFrame);

        return created;
    }

    private void DestroyUnasked<TDescription, T>(
        Dictionary<ResourceHandle<T>, Named<TDescription, T>> named,
        Action<Resources, T> destroy
    )
        where T : struct
    {
        foreach ((ResourceHandle<T> id, Named<TDescription, T> entry) in named)
        {
            if (_askFrame - entry.Asked < UnusedFrames)
                continue;

            destroy(this, entry.Made);
            named.Remove(id);
        }
    }

    private Result<GpuBuffer> Create(BufferDescription description)
    {
        Result<GpuBuffer> created = api.CreateBuffer(description);
        if (created.Ok)
            _bufferUploads[created.Value.Id] = new Uploads(description.Name);

        return created;
    }

    private void Destroy(GpuBuffer buffer)
    {
        api.Destroy(buffer);
        _bufferUploads.Remove(buffer.Id);
        _bufferFills.Remove(buffer.Id);
    }

    // Gets room in the frame's upload ring, and adds the bytes to what the resource got. A resource without a name
    // here, such as a transient texture, is not counted by name.
    private GpuUpload Stage(Dictionary<uint, Uploads> uploads, uint id, int bytes, bool isAlone)
    {
        GpuUpload upload = api.BeginUpload(bytes);
        if (upload.Buffer.IsNone)
        {
            graph.State.FailUpload(isAlone);

            return upload;
        }

        _staged = (_staged.Count + 1, _staged.Bytes + bytes);
        ref Uploads into = ref CollectionsMarshal.GetValueRefOrNullRef(uploads, id);
        if (Unsafe.IsNullRef(ref into))
            return upload;

        if (into.Frame != Frame)
            into = into with { Frame = Frame, FrameBytes = 0 };

        into = into with { Bytes = into.Bytes + bytes, FrameBytes = into.FrameBytes + bytes };

        return upload;
    }

    private void ThrowIfNotOnRender()
    {
        if (!threads.IsCurrent(EngineThread.Render))
            throw new InvalidOperationException("The GPU's resources are the render thread's.");
    }

    // A named resource, the description it was made to, and the frame that last asked for it, as a count of the
    // frames in which each step could ask.
    private record struct Named<TDescription, T>(TDescription Description, T Made, ulong Asked);

    // What a texture or a buffer that outlives its frame holds: the view that it is of, or null when the views share
    // it, and for a kept one, what its step said that it is made from. Then the last frame in which a pass that ran
    // wrote it, or null when none did since that changed, the last frame that left out a pass that writes it, and the
    // last frame that uploaded into it.
    private record struct Fill(
        string Name,
        int? View,
        object? From = null,
        ulong? Written = null,
        ulong? Missed = null,
        ulong? Uploaded = null
    );

    // A texture that a step writes in one frame and reads in the next: the texture of the frame that asked last, the
    // texture of the frame that asked before it, the frame of their last swap, and the frame that last asked, as a
    // count of the frames in which each step could ask.
    private record struct History(
        TextureDescription Description,
        GpuTexture Current,
        GpuTexture Previous,
        ulong Swapped,
        ulong Asked
    );

    // What a named resource got since it was made: the bytes of all its uploads, the bytes of those of the last
    // frame that uploaded into it, and for a pool the bytes of it that are in use, else -1.
    private readonly record struct Uploads(
        string Name,
        long Bytes = 0,
        ulong Frame = 0,
        long FrameBytes = 0,
        long UsedBytes = -1
    );

    /// <summary>
    /// The constants of Core's own steps.
    /// </summary>
    internal static class Constants
    {
        /// <summary>
        /// The row of each view, as <c>View/View.slang</c>'s <c>GpuView</c>.
        /// </summary>
        internal static readonly ResourceHandle<GpuBuffer> View = new("View");

        /// <summary>
        /// The world's constants.
        /// </summary>
        internal static readonly ResourceHandle<GpuBuffer> World = new("World");

        internal static readonly ResourceHandle<GpuBuffer> EncodeOutputConstants = new("Encode output constants");

        internal static readonly ResourceHandle<GpuBuffer> Cover = new("Cover");

        internal static readonly ResourceHandle<GpuBuffer> OcclusionBakeConstants = new("Occlusion bake constants");

        internal static readonly ResourceHandle<GpuBuffer> OcclusionBakeView = new("Occlusion bake view");
    }

    /// <summary>
    /// The buffers of Core's own steps.
    /// </summary>
    internal static class Buffers
    {
        internal static readonly ResourceHandle<GpuBuffer> Instances = new("Instances");

        internal static readonly ResourceHandle<GpuBuffer> Batches = new("Batches");

        internal static readonly ResourceHandle<GpuBuffer> Draws = new("Draws");

        internal static readonly ResourceHandle<GpuBuffer> FailureTable = new("Failure table");

        internal static readonly ResourceHandle<GpuBuffer> ImageTable = new("Image table");

        internal static readonly ResourceHandle<GpuBuffer> Materials = new("Materials");

        internal static readonly ResourceHandle<GpuBuffer> WorldIndices = new("World indices");

        internal static readonly ResourceHandle<GpuBuffer> WorldMeshes = new("World meshes");

        internal static readonly ResourceHandle<GpuBuffer> WorldVertices = new("World vertices");

        internal static readonly ResourceHandle<GpuBuffer> FailureBanner = new("Failure banner");

        internal static readonly ResourceHandle<GpuBuffer> Screenshot = new("Screenshot");

        internal static readonly ResourceHandle<GpuBuffer> HdrScreenshot = new("HDR screenshot");
    }

    /// <summary>
    /// The textures of Core's own steps.
    /// </summary>
    internal static class Textures
    {
        internal static readonly ResourceHandle<GpuTexture> Depth = new("Depth");

        internal static readonly ResourceHandle<GpuTexture> OcclusionBakeDepth = new("Occlusion bake depth");

        internal static readonly ResourceHandle<GpuTexture> Output = new("Output");

        internal static readonly ResourceHandle<GpuTexture> ComposedWindow = new("Composed window");

        internal static readonly ResourceHandle<GpuTexture> HdrWindow = new("HDR window");
    }

    // Holds what a kept resource is made from, so that the value is compared and set with no boxing.
    private sealed class MadeFrom<T>
        where T : struct
    {
        public T Value { get; set; }
    }
}
