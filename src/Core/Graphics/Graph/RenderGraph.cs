using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Drawing;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Magic.Debugging;
using Magic.Graphics.Api;
using Magic.Graphics.Shaders;
using Magic.Graphics.Steps;
using Magic.Media;
using Magic.Utils;

namespace Magic.Graphics.Graph;

/// <summary>
/// A frame's passes as data: compute and draw passes, and transfers that the graph gathers into passes of their own.
/// </summary>
/// <remarks>
/// <para>
/// Core holds one graph. <c>Gems.Render</c> schedules Core and gem render steps, which record passes into the graph.
/// The result of <see cref="Finish"/> goes to <see cref="IGraphicsApi.Present"/>. Transfers are uploads, clears, blits
/// and readbacks.
/// </para>
/// <para>
/// A gem shares an image of each view with other gems through an <see cref="ImageKey"/>: <see cref="Write"/> and
/// <see cref="Read"/> give it to a pass.
/// </para>
/// <para>
/// Each method's parameters show which fields of a <see cref="GpuCommand"/> its kind reads. A gem that cannot record a
/// part of its frame tells <see cref="RenderFrame.Fail"/> and goes on. Use it only on the render thread, unless a
/// member says otherwise.
/// </para>
/// </remarks>
public sealed class RenderGraph
{
    // The rows of the image table: one for each image of each view of the frame.
    private const int TableRows = 256;

    // The most writes of one image in a view: a bit of a uint for each, from 1.
    private const uint MaxWrites = 31;

    private const string NoProvider = "there is no GPU provider.";

    // The frame's passes in view order, before Finish sorts each view by stage.
    private readonly List<GpuPass> _passes = [];

    // The sort key of each recorded pass: its stage's order, then the order recorded.
    private readonly List<long> _passKeys = [];

    private readonly FrameList<ViewPasses> _viewPasses = new();

    private readonly FrameList<Image> _viewImages = new();

    // The uses of the frame's passes. The open pass's uses start at _openUses.
    private readonly FrameList<GpuUse> _uses = new();

    // The commands of the frame's passes. The open pass's commands start at _openCommands.
    private readonly FrameList<GpuCommand> _commands = new();

    // The passes of the views before this one, in the order they run.
    private readonly FrameList<GpuPass> _ordered = new();

    // The index in _ordered of the first pass of each batch.
    private readonly FrameList<int> _batchStarts = new();

    private readonly PassBatches _batches = new();

    // The names of the passes that WarnIfWritesNothing warned about, so each warns one time.
    private readonly HashSet<string> _loggedWritesNothing = [];

    // The names of the passes that a gem never ended, so each logs its error one time.
    private readonly HashSet<string> _loggedNeverEnded = [];

    // The images of this view, in the order of their first use, and the index of each by its key's name.
    private readonly List<Image> _images = [];

    private readonly Dictionary<ResourceHandle<GpuTexture>, int> _imageIndices = [];

    // The image uses of the frame's passes. The open pass's image uses start at _openImageUses.
    private readonly FrameList<ImageUse> _imageUses = new();

    // What Link said in this frame: for the id of a buffer, where the resources that its rows name are in _linked.
    private readonly Dictionary<uint, (int Start, int Count)> _links = [];

    private readonly FrameList<Resource> _linked = new();

    // The open pass, while _isPassOpen. A plain field, not a nullable one: each read of a nullable copied the pass.
    private GpuPass _pass;

    private bool _isPassOpen;

    private int _openUses;

    private int _openCommands;

    private int _openImageUses;

    // The buffer that holds a row for each image of the frame. None until a pass of the frame uses an image.
    private GpuBuffer _table;

    // The view whose passes the gems record, from 0 in each frame, and its first row in the image table.
    private int _view;

    private int _viewRow;

    private int _viewPassStart;

    private readonly Log _log;

    internal RenderGraph(RenderState state, Log log)
    {
        State = state;
        _log = log;
    }

    /// <summary>
    /// The image that the frame shows in the window, or none without a GPU provider.
    /// </summary>
    public GpuTexture WindowTarget => Gpu?.WindowTarget ?? default;

    // Whether the window keeps the picture that it shows, in place of the views of the frames that come. The frame
    // that starts reads it, so a part sets it at the end of the frame before.
    internal bool IsWindowHeld { get; set; }

    // The resources of the GPU, which the asks of the gems go to. Null while no gem provides the GPU.
    // It is set after the graph is made, as the two need each other: the asks go from here to the resources, and the
    // resources record their uploads here. The graph is there in each run, and is made before any gem.
    internal GpuResources? Gpu { get; set; }

    // The failures of the frame, for what Finish finds after the steps have run. What a step does tells its own frame.
    internal RenderState State { get; }

    /// <summary>
    /// Begins a compute pass that runs <paramref name="shader"/> with <paramref name="constants"/>.
    /// </summary>
    /// <remarks>
    /// A dispatch ends it. Declare what it reads and writes on the returned pass, then dispatch. The frame leaves the
    /// pass out while the shader is not built.
    /// </remarks>
    public ComputePass Compute(string name, in ShaderEntry shader, in GpuConstants constants, RenderStage stage)
    {
        Begin(
            new()
            {
                Name = name,
                Stage = stage,
                Shader = shader,
            }
        );
        Add(new GpuCommand { Kind = GpuCommandKind.PushConstants, Constants = constants });

        return new ComputePass(this);
    }

    /// <summary>
    /// Begins a draw pass with <paramref name="shaders"/> into <paramref name="targets"/>.
    /// </summary>
    /// <remarks>
    /// A draw ends it. Declare what it reads on the returned pass, then draw. The frame leaves the pass out while the
    /// shaders are not built. It still clears each target that the pass loads with <see cref="TargetLoad.Clear"/>.
    /// </remarks>
    public DrawPass Draw(
        string name,
        in DrawShaders shaders,
        in GpuRenderTargets targets,
        in GpuConstants constants,
        RenderStage stage
    )
    {
        Begin(
            new()
            {
                Name = name,
                Stage = stage,
                Targets = targets,
                DrawShaders = shaders,
            }
        );
        for (int i = 0; i < targets.ColorCount; i++)
        {
            Use(targets.GetColorTarget(i).Texture, GpuAccess.ColorTarget, 0);
        }

        if (targets.Depth is { } depth)
            Use(depth.Texture, GpuAccess.DepthTarget, 0);

        Add(new GpuCommand { Kind = GpuCommandKind.PushConstants, Constants = constants });

        return new DrawPass(this);
    }

    /// <summary>
    /// Gets the texture of this frame under the description's name, for the frame's view.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Its contents do not carry from the frame before, so the frame's first pass that uses it writes it. Ask in each
    /// frame that uses it. The heap id is known at once, to write into constants. Each pass that reads or writes it
    /// must declare the use.
    /// </para>
    /// <para>
    /// A step that reads in the next frame what it writes now asks for <see cref="GetPrevious"/> of the same
    /// description. Core then keeps the texture for one more frame.
    /// </para>
    /// </remarks>
    /// <returns>
    /// No texture when it was not made, which it tells the frame (<see cref="RenderFrame.LacksResource"/>).
    /// </returns>
    public GpuTexture GetTexture(in RenderFrame frame, in TextureDescription description) =>
        TryGetGpu(frame, out GpuResources? gpu)
            ? GpuResources.Take(frame, gpu.TryGetFrameTexture(description, frame.OwnView))
            : default;

    /// <summary>
    /// Gets what the passes of the frame before wrote into the texture that <see cref="GetTexture"/> gave under the
    /// description's name, for the frame's view.
    /// </summary>
    /// <remarks>
    /// <para>
    /// It gives none when the frame before wrote nothing there.
    /// </para>
    /// <para>
    /// It gives none for a new name and after a changed description, such as a new size. It also gives none after a
    /// frame that did not ask, and after a frame that left out a pass that writes the texture, or that makes what such
    /// a pass reads, such as a pass whose shader builds. A step that gets none starts again from what this frame holds.
    /// </para>
    /// <para>
    /// Core keeps the texture of each frame for the next frame, and tells from the passes that ran if it holds what
    /// the step wrote. So the step keeps no texture, no swap of two textures and no count of frames.
    /// </para>
    /// </remarks>
    /// <returns>
    /// No texture when there is none to read, and when it was not made, which it tells the frame
    /// (<see cref="RenderFrame.LacksResource"/>).
    /// </returns>
    public GpuTexture GetPrevious(in RenderFrame frame, in TextureDescription description) =>
        TryGetGpu(frame, out GpuResources? gpu)
            ? GpuResources.Take(frame, gpu.TryGetPrevious(description, frame.OwnView))
            : default;

    /// <summary>
    /// Gets the texture under the description's name that stays from frame to frame, for the frame's view, and
    /// whether the step must fill it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <paramref name="madeFrom"/> is the value that the step makes the contents from, such as the constants of the
    /// sky for the sky's light. The texture is stale when it is new, after a changed description, when
    /// <paramref name="madeFrom"/> is not equal to that of the ask before, and after a flush. It stays stale until a
    /// frame in which each pass that writes it ran. So a step fills the texture in each frame that gives it as stale,
    /// and a pass that the frame left out, such as a pass whose shader builds, is recorded again in the next frame.
    /// </para>
    /// <para>
    /// An upload fills the texture as a pass does. What an upload gave last is not stale after a flush: it is the
    /// step's own data, which no frame before made.
    /// </para>
    /// <para>
    /// Ask in each frame that uses the texture. One that no frame asked for in a few frames is destroyed. The step
    /// keeps no copy of <paramref name="madeFrom"/> and no count of frames.
    /// </para>
    /// </remarks>
    /// <returns>
    /// No texture, as stale, when it was not made, which it tells the frame
    /// (<see cref="RenderFrame.LacksResource"/>).
    /// </returns>
    public Kept<GpuTexture> GetKept<TFrom>(in RenderFrame frame, in TextureDescription description, in TFrom madeFrom)
        where TFrom : struct, IEquatable<TFrom>
    {
        Result<Kept<GpuTexture>> kept = Gpu is { } gpu
            ? gpu.TryGetKept(description, frame.OwnView, madeFrom)
            : Result.Failure(NoProvider);
        if (kept.Ok)
            return kept.Value;

        frame.FailAsk(kept.Error);

        return new Kept<GpuTexture>(default, true);
    }

    /// <summary>
    /// Gets a kept texture that is made from nothing that changes while its description stays the same.
    /// </summary>
    /// <remarks>
    /// See <see cref="GetKept{TFrom}(in RenderFrame, in TextureDescription, in TFrom)"/>.
    /// </remarks>
    public Kept<GpuTexture> GetKept(in RenderFrame frame, in TextureDescription description) =>
        GetKept(frame, description, 0);

    /// <summary>
    /// Gets the buffer under the description's name that stays from frame to frame, for the frame's view, and whether
    /// the step must fill it.
    /// </summary>
    /// <remarks>
    /// See <see cref="GetKept{TFrom}(in RenderFrame, in TextureDescription, in TFrom)"/>. An upload fills the buffer as
    /// a pass does. A buffer that only changed its size keeps its contents.
    /// </remarks>
    /// <returns>
    /// No buffer, as stale, when it was not made, which it tells the frame (<see cref="RenderFrame.LacksResource"/>).
    /// </returns>
    public Kept<GpuBuffer> GetKept<TFrom>(in RenderFrame frame, in BufferDescription description, in TFrom madeFrom)
        where TFrom : struct, IEquatable<TFrom>
    {
        Result<Kept<GpuBuffer>> kept = Gpu is { } gpu
            ? gpu.TryGetKept(description, frame.OwnView, madeFrom)
            : Result.Failure(NoProvider);
        if (kept.Ok)
            return kept.Value;

        frame.FailAsk(kept.Error);

        return new Kept<GpuBuffer>(default, true);
    }

    /// <summary>
    /// Gets a kept buffer that is made from nothing that changes while its description stays the same.
    /// </summary>
    /// <remarks>
    /// See <see cref="GetKept{TFrom}(in RenderFrame, in BufferDescription, in TFrom)"/>.
    /// </remarks>
    public Kept<GpuBuffer> GetKept(in RenderFrame frame, in BufferDescription description) =>
        GetKept(frame, description, 0);

    /// <summary>
    /// Gets the buffer under the description's name, for the frame's view, made on the first ask.
    /// </summary>
    /// <remarks>
    /// While each frame asks with the same description, each ask gives the same buffer. When only the size changes,
    /// the new buffer gets as much of the old contents as fits, before the frame's passes. A buffer that no frame
    /// asked for in a few frames is destroyed. A step that must know if the buffer still holds what it filled asks
    /// for <see cref="GetKept{TFrom}(in RenderFrame, in BufferDescription, in TFrom)"/>.
    /// </remarks>
    /// <returns>
    /// No buffer when it was not made, which it tells the frame (<see cref="RenderFrame.LacksResource"/>).
    /// </returns>
    public GpuBuffer GetBuffer(in RenderFrame frame, in BufferDescription description) =>
        TryGetGpu(frame, out GpuResources? gpu)
            ? GpuResources.Take(frame, gpu.TryGetBuffer(description, frame.View))
            : default;

    /// <summary>
    /// Gets the sampler for <paramref name="description"/>: the same one for each ask with the same description, in
    /// each view.
    /// </summary>
    /// <remarks>
    /// It lives until the GPU provider shuts down.
    /// </remarks>
    /// <returns>
    /// No sampler when it was not made, which it tells the frame (<see cref="RenderFrame.LacksResource"/>).
    /// </returns>
    public GpuSampler GetSampler(in RenderFrame frame, in SamplerDescription description) =>
        TryGetGpu(frame, out GpuResources? gpu) ? GpuResources.Take(frame, gpu.TryGetSampler(description)) : default;

    /// <summary>
    /// Gets the buffer <paramref name="handle"/> of the frame's view with <paramref name="constants"/> in it: the
    /// constants of a pass.
    /// </summary>
    /// <returns>
    /// No buffer on a failure, which it tells the frame (<see cref="RenderFrame.LacksResource"/>).
    /// </returns>
    public GpuBuffer GetConstants<T>(in RenderFrame frame, ResourceHandle<GpuBuffer> handle, in T constants)
        where T : unmanaged
    {
        GpuBuffer buffer = GetBuffer(frame, new BufferDescription(handle, Unsafe.SizeOf<T>()));

        return Upload(frame, buffer, new ReadOnlySpan<T>(in constants)) ? buffer : default;
    }

    /// <summary>
    /// Gets the buffer <paramref name="handle"/> of the frame's view with <paramref name="rows"/> in it.
    /// </summary>
    /// <remarks>
    /// The buffer grows to hold them. No rows give no buffer.
    /// </remarks>
    /// <returns>
    /// No buffer on a failure, which it tells the frame (<see cref="RenderFrame.LacksResource"/>).
    /// </returns>
    public GpuBuffer GetRows<T>(in RenderFrame frame, ResourceHandle<GpuBuffer> handle, ReadOnlySpan<T> rows)
        where T : unmanaged
    {
        if (!TryGetGpu(frame, out _) || rows.IsEmpty)
            return default;

        long bytes = (long)rows.Length * Unsafe.SizeOf<T>();
        GpuBuffer buffer = GetBuffer(frame, BufferDescription.CreateGrowing(handle, bytes));

        return Upload(frame, buffer, rows) ? buffer : default;
    }

    /// <summary>
    /// Gets the state of all <paramref name="shaders"/>: failed if any failed, else loading while any loads, else
    /// reloading while any is built again, else ready.
    /// </summary>
    /// <remarks>
    /// Without a GPU provider, they are failed. Each is asked, so the first ask starts all of their builds.
    /// </remarks>
    public GpuState GetState(params ReadOnlySpan<ShaderEntry> shaders) => Gpu?.GetState(shaders) ?? GpuState.Failed;

    /// <summary>
    /// Whether each of <paramref name="shaders"/> is built, so that a step can record the passes that run them.
    /// </summary>
    /// <remarks>
    /// When one of them failed, it tells <paramref name="frame"/> that the gem lacks a shader. A step asks it first,
    /// and returns for this frame when the answer is false. The first ask starts the builds. While a shader builds, it
    /// tells nothing. A step that must tell a shader that builds from one that failed asks <see cref="GetState"/>.
    /// </remarks>
    public bool IsReady(in RenderFrame frame, params ReadOnlySpan<ShaderEntry> shaders)
    {
        if (!TryGetGpu(frame, out GpuResources? gpu))
            return false;

        GpuState state = gpu.GetState(shaders);
        if (state == GpuState.Failed)
            frame.FailShader();

        return state.IsUsable;
    }

    /// <summary>
    /// Copies <paramref name="rows"/> into <paramref name="to"/> at <paramref name="offset"/> bytes, before the
    /// frame's passes.
    /// </summary>
    /// <returns>
    /// False when the frame has no room for the upload, which it tells the frame
    /// (<see cref="RenderFrame.LacksResource"/>). Then nothing is copied, and the caller keeps the rows as not sent.
    /// </returns>
    public bool Upload<T>(in RenderFrame frame, GpuBuffer to, ReadOnlySpan<T> rows, ulong offset = 0)
        where T : unmanaged => Gpu?.Upload(frame, to, rows, offset) ?? false;

    /// <summary>
    /// Gets <paramref name="rows"/> rows to write, which are copied into <paramref name="to"/> at
    /// <paramref name="offset"/> bytes before the frame's passes.
    /// </summary>
    /// <remarks>
    /// Write them before the frame is presented. Zero rows record nothing. When the frame has no room for the upload,
    /// it gives an empty span and tells the frame (<see cref="RenderFrame.LacksResource"/>), and the caller keeps the
    /// rows as not sent. A buffer that was not made gets nothing: its ask told the frame.
    /// </remarks>
    public Span<T> Upload<T>(scoped in RenderFrame frame, GpuBuffer to, int rows, ulong offset = 0)
        where T : unmanaged => Gpu is { } gpu ? gpu.Upload<T>(frame, to, rows, offset) : [];

    /// <summary>
    /// Copies <paramref name="pixels"/>, a whole level of the first layer tightly packed, into <paramref name="to"/>'s
    /// <paramref name="level"/>, before the frame's passes.
    /// </summary>
    /// <returns>
    /// False when the frame has no room for the upload, which it tells the frame
    /// (<see cref="RenderFrame.LacksResource"/>). Then nothing is copied, and the caller keeps the pixels as not sent.
    /// </returns>
    public bool Upload(in RenderFrame frame, GpuTexture to, ReadOnlySpan<byte> pixels, int level = 0) =>
        Gpu?.Upload(frame, to, pixels, level) ?? false;

    /// <summary>
    /// Reads <paramref name="bytes"/> bytes of <paramref name="buffer"/> at <paramref name="offset"/>, as the frame
    /// that last recorded <see cref="ReadBack(GpuBuffer, RenderStage)"/> of it left them.
    /// </summary>
    public Task<Result<ReadOnlyMemory<byte>>> ReadBackAsync(
        GpuBuffer buffer,
        long offset,
        int bytes,
        CancellationToken cancel
    ) =>
        Gpu?.ReadBackAsync(buffer, offset, bytes, cancel)
        ?? Task.FromResult<Result<ReadOnlyMemory<byte>>>(Result.Failure(NoProvider));

    /// <summary>
    /// Gets the description that <paramref name="texture"/> was made with.
    /// </summary>
    public TextureDescription GetDescription(GpuTexture texture) => Gpu?.GetDescription(texture) ?? default;

    /// <summary>
    /// Gets the image of <paramref name="key"/> in this view for a pass to read.
    /// </summary>
    /// <remarks>
    /// Declare it on the pass with <see cref="ComputePass.Reads(in ImageRef)"/> or
    /// <see cref="DrawPass.Reads(in ImageRef)"/>. The call makes nothing. While no pass of the view writes the image, a
    /// shader's read of it gives the key's default. The passes that write the image record before the passes that read
    /// it: in an earlier stage, or first in the same stage. A read that records before the write is a failure of the
    /// frame.
    /// </remarks>
    /// <returns>None when the frame has no room for the image, which it tells <see cref="RenderFrame.Fail"/>.</returns>
    /// <exception cref="InvalidOperationException">
    /// Another key with the same name is in use in the view.
    /// </exception>
    public ImageRef Read(in RenderFrame frame, in ImageKey key)
    {
        if (!TryAddImage(frame, key, out int image))
            return ImageRef.None;

        return new(_table, (uint)(_viewRow + image), 0);
    }

    /// <summary>
    /// Gets the image of <paramref name="key"/> in this view for a pass to write, at the key's size of
    /// <paramref name="viewSize"/>, the view's size in pixels.
    /// </summary>
    /// <remarks>
    /// Declare it on the pass with <see cref="ComputePass.Writes(in ImageRef)"/>. The first write makes the image as a
    /// transient texture. The write that runs first in the view overwrites it, and each later write multiplies into it.
    /// Two writes run in the order of their stages, and in the order recorded in one stage.
    /// </remarks>
    /// <returns>
    /// None when the image cannot be made or the frame has no room for it, which it tells
    /// <see cref="RenderFrame.Fail"/>.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// Another key with the same name is in use in the view.
    /// </exception>
    public ImageRef Write(in RenderFrame frame, in ImageKey key, Size viewSize) => AddWrite(frame, key, viewSize, true);

    /// <summary>
    /// Gets the image of <paramref name="key"/> in this view for a pass that reads what the writes before it left, at
    /// the key's size of <paramref name="viewSize"/>.
    /// </summary>
    /// <remarks>
    /// Its shader reads them with <c>LoadEarlier</c> and stores nothing. Declare it on the pass with
    /// <see cref="ComputePass.Writes(in ImageRef)"/>. The pass runs among the writes of the image, in the order of its
    /// stage and of its recording, as a write does: after the writes of earlier stages, and before the passes that read
    /// the image. It is never the write that overwrites the image, so the next write multiplies into what the earlier
    /// writes left. Where no write ran before it, <c>LoadEarlier</c> gives the key's default.
    /// </remarks>
    /// <returns>
    /// None when the image cannot be made or the frame has no room for it, which it tells
    /// <see cref="RenderFrame.Fail"/>.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// Another key with the same name is in use in the view.
    /// </exception>
    public ImageRef ReadEarlier(in RenderFrame frame, in ImageKey key, Size viewSize) =>
        AddWrite(frame, key, viewSize, false);

    /// <summary>
    /// Level 0 of <paramref name="from"/> stretched over <paramref name="part"/> of level 0 of <paramref name="to"/>,
    /// in pixels from its top left, or over all of it when the part is empty, read with <paramref name="filter"/>; the
    /// formats may differ, in <paramref name="stage"/>.
    /// </summary>
    public void Blit(GpuTexture from, GpuTexture to, Rectangle part, TextureFilter filter, RenderStage stage)
    {
        UseInTransfer(GetUse(from, GpuAccess.CopySource), stage);
        UseInTransfer(GetUse(to, GpuAccess.CopyDestination), stage);
        Add(
            new()
            {
                Kind = GpuCommandKind.BlitTexture,
                Id = from.Id,
                Id2 = to.Id,
                Offset2 = ((ulong)(uint)part.X << 32) | (uint)part.Y,
                Size = ((ulong)(uint)part.Width << 32) | (uint)part.Height,
                X = (uint)filter,
            }
        );
    }

    /// <summary>
    /// Copies level 0 of <paramref name="from"/> into level 0 of <paramref name="to"/>, texel for texel, with the bytes
    /// unchanged.
    /// </summary>
    /// <remarks>
    /// The two textures have the same size, and formats with texels of the same size. No color is converted, so a
    /// picture encoded for the screen goes into an sRGB texture as it is.
    /// </remarks>
    public void Copy(GpuTexture from, GpuTexture to, RenderStage stage)
    {
        UseInTransfer(GetUse(from, GpuAccess.CopySource), stage);
        UseInTransfer(GetUse(to, GpuAccess.CopyDestination), stage);
        Add(
            new()
            {
                Kind = GpuCommandKind.CopyTexture,
                Id = from.Id,
                Id2 = to.Id,
            }
        );
    }

    /// <summary>
    /// Copies the blocks of a whole level of a block compressed texture from <paramref name="from"/>, tightly packed
    /// from byte <paramref name="offset"/>, into level <paramref name="level"/> of <paramref name="to"/>.
    /// </summary>
    /// <remarks>
    /// A pass of the same stage can write the buffer first, as the order of recording sets.
    /// </remarks>
    public void CopyBufferToTexture(GpuBuffer from, ulong offset, GpuTexture to, int level, RenderStage stage)
    {
        UseInTransfer(GetUse(from, GpuAccess.CopySource), stage);
        UseInTransfer(GetUse(to, GpuAccess.CopyDestination, level), stage);
        Add(
            new()
            {
                Kind = GpuCommandKind.CopyBufferToTexture,
                Id = from.Id,
                Offset = offset,
                Id2 = to.Id,
                X = (uint)level,
            }
        );
    }

    /// <summary>
    /// Copies level 0 of the first layer of <paramref name="from"/>, tightly packed, into the
    /// <see cref="BufferUsages.Readback"/> buffer <paramref name="to"/>.
    /// </summary>
    /// <remarks>
    /// The host can read the buffer after the frame finishes on the GPU.
    /// </remarks>
    public void ReadBack(GpuTexture from, GpuBuffer to, RenderStage stage)
    {
        UseInTransfer(GetUse(from, GpuAccess.CopySource), stage);
        UseInTransfer(GetUse(to, GpuAccess.CopyDestination), stage);
        Add(
            new()
            {
                Kind = GpuCommandKind.CopyTextureToBuffer,
                Id = from.Id,
                Id2 = to.Id,
            }
        );
        UseInTransfer(GetUse(to, GpuAccess.HostRead), stage);
    }

    /// <summary>
    /// Lets the host read what the passes before wrote into <paramref name="buffer"/>, a
    /// <see cref="BufferUsages.Readback"/> buffer that shaders write, after the frame finishes on the GPU.
    /// </summary>
    public void ReadBack(GpuBuffer buffer, RenderStage stage) =>
        UseInTransfer(GetUse(buffer, GpuAccess.HostRead), stage);

    /// <summary>
    /// Says that the rows of <paramref name="buffer"/> name <paramref name="resources"/>, for this frame: a pass that
    /// is recorded after this call and reads the buffer in a shader reads them too.
    /// </summary>
    /// <remarks>
    /// The maker of the buffer calls it after its own passes that write one of <paramref name="resources"/>.
    /// </remarks>
    public void Link(GpuBuffer buffer, params ReadOnlySpan<Resource> resources)
    {
        _links[buffer.Id] = (_linked.Count, resources.Length);
        resources.CopyTo(_linked.Append(resources.Length));
    }

    /// <summary>
    /// Sets each byte of <paramref name="buffer"/> to 0, before the passes of the frame.
    /// </summary>
    public void Clear(GpuBuffer buffer)
    {
        UseInTransfer(GetUse(buffer, GpuAccess.CopyDestination), RenderStage.Prepare);
        Add(new() { Kind = GpuCommandKind.FillBuffer, Id = buffer.Id });
    }

    // Resolves and orders each view's passes, then empties the graph. An open pass is left out.
    internal GpuCommands Finish()
    {
        EndView();

        int insertedPasses = 0;
        foreach (ViewPasses view in _viewPasses.Memory.Span)
        {
            _images.Clear();
            foreach (Image image in _viewImages.Memory.Span.Slice(view.ImageStart, view.ImageCount))
            {
                _images.Add(image);
            }

            _viewRow = view.Row;
            int passStart = view.PassStart + insertedPasses;

            // The view's passes go in stage order, and in the order recorded inside a stage.
            CollectionsMarshal
                .AsSpan(_passKeys)
                .Slice(view.PassStart, view.PassCount)
                .Sort(CollectionsMarshal.AsSpan(_passes).Slice(passStart, view.PassCount));

            int passCount = _passes.Count;
            if (_images.Count > 0)
                ResolveImages(passStart, view.PassCount);

            int viewPassCount = view.PassCount + (_passes.Count - passCount);
            _batches.Order(CollectionsMarshal.AsSpan(_passes).Slice(passStart, viewPassCount), _ordered, _batchStarts);
            insertedPasses += viewPassCount - view.PassCount;
        }

        // The lists keep their arrays, so the commands hold until the next frame writes over them.
        GpuCommands commands = new(_ordered.Memory, _batchStarts.Memory);
        _passes.Clear();
        _passKeys.Clear();
        _viewPasses.Clear();
        _viewImages.Clear();
        _ordered.Clear();
        _batchStarts.Clear();
        _uses.Clear();
        _commands.Clear();
        _imageUses.Clear();
        _images.Clear();
        _imageIndices.Clear();
        _links.Clear();
        _linked.Clear();
        _openUses = 0;
        _openCommands = 0;
        _openImageUses = 0;
        _table = GpuBuffer.None;
        _view = 0;
        _viewRow = 0;
        _viewPassStart = 0;

        return commands;
    }

    // Records the copy of what GpuResources staged into the buffer, in a transfer of the stage that prepares.
    internal void Copy(in GpuUpload from, GpuBuffer to, ulong offset, int bytes)
    {
        UseInTransfer(GetUse(to, GpuAccess.CopyDestination), RenderStage.Prepare);
        Add(
            new()
            {
                Kind = GpuCommandKind.CopyBuffer,
                Id = from.Buffer.Id,
                Offset = from.Offset,
                Id2 = to.Id,
                Offset2 = offset,
                Size = (ulong)bytes,
            }
        );
    }

    // Records the copy of what GpuResources staged into the level. The same level filled two times in a frame gets a
    // pass each.
    internal void Copy(in GpuUpload from, GpuTexture to, int level)
    {
        UseInTransfer(GetUse(to, GpuAccess.CopyDestination, level), RenderStage.Prepare);
        Add(
            new()
            {
                Kind = GpuCommandKind.CopyBufferToTexture,
                Id = from.Buffer.Id,
                Offset = from.Offset,
                Id2 = to.Id,
                X = (uint)level,
            }
        );
    }

    internal void Add(in GpuCommand command)
    {
        ThrowIfNotInPass();
        _commands.Add(command);
    }

    internal void EndPass()
    {
        ThrowIfNotInPass();
        WarnIfWritesNothing(_pass);
        _passKeys.Add(((long)_pass.Stage.Order << 32) | (uint)_passes.Count);
        InsertPass(_passes.Count);
    }

    // The texture of the frame's view that lives inside the frame, for a handle of Core. Its memory is shared with
    // the other transient textures, so no frame reads what the frame before wrote there.
    internal GpuTexture GetTransientTexture(in RenderFrame frame, in TextureDescription description) =>
        TryGetGpu(frame, out GpuResources? gpu)
            ? GpuResources.Take(frame, gpu.TryGetTransientTexture(description, frame.View))
            : default;

    // A shader read of a buffer also reads what Link said that its rows name. A use that the pass holds already
    // brought them in before.
    internal void Use(Resource resource, GpuAccess access, int level = -1)
    {
        GpuUse use = GetUse(resource, access, level);
        bool isLinked =
            access == GpuAccess.ShaderRead
            && !resource.IsTexture
            && !_uses.GetFrom(_openUses).Span.Contains(use)
            && _links.ContainsKey(resource.Id);
        AddUse(use);
        if (!isLinked)
            return;

        (int start, int count) = _links[resource.Id];
        for (int i = start; i < start + count; i++)
        {
            Use(_linked.Memory.Span[i], access);
        }
    }

    internal void Use(scoped ReadOnlySpan<Resource> resources, GpuAccess access)
    {
        foreach (Resource resource in resources)
        {
            Use(resource, access);
        }
    }

    // A read uses the image's texture only if a pass writes it, which the graph knows when it orders the view.
    internal void Use(in ImageRef image, bool isWrite)
    {
        if (image.IsNone)
            return;

        int index = (int)image.Slot - _viewRow;
        if (image.Table != _table || index < 0 || index >= _images.Count)
            throw new ArgumentException("The image is not one of this view's.", nameof(image));

        if ((image.Write > 0) != isWrite)
        {
            throw new ArgumentException(
                isWrite ? "The image was given to read, not to write." : "The image was given to write, not to read.",
                nameof(image)
            );
        }

        Use(_table, GpuAccess.ShaderRead);
        if (isWrite)
            Use(_images[index].Texture, GpuAccess.ShaderWrite);

        _imageUses.Add(new(index, image.Write));
    }

    // Leaves out the open compute or draw pass of a gem that threw. Its failure is already told.
    internal void LeaveOutOpenPass()
    {
        if (!_isPassOpen || _pass.Kind == GpuPassKind.Transfer)
            return;

        _uses.RemoveFrom(_openUses);
        _commands.RemoveFrom(_openCommands);
        _imageUses.RemoveFrom(_openImageUses);
        _isPassOpen = false;
    }

    // Records this view's boundary. Finish resolves and orders its passes with the other views.
    internal void EndView()
    {
        EndOpenPass();
        _viewPasses.Add(
            new ViewPasses(_viewPassStart, _passes.Count - _viewPassStart, _viewImages.Count, _images.Count, _viewRow)
        );
        CollectionsMarshal.AsSpan(_images).CopyTo(_viewImages.Append(_images.Count));
        _viewPassStart = _passes.Count;
        _viewRow += _images.Count;
        _images.Clear();
        _imageIndices.Clear();
        _view++;
    }

    private static GpuUse GetUse(Resource resource, GpuAccess access, int level = -1) =>
        new()
        {
            Id = resource.Id,
            IsTexture = resource.IsTexture,
            Access = access,
            Level = level,
        };

    // Gives the GPU's resources, or tells the frame that its step lacks what it asks for.
    private bool TryGetGpu(in RenderFrame frame, [NotNullWhen(true)] out GpuResources? gpu)
    {
        gpu = Gpu;
        if (gpu is not null)
            return true;

        frame.FailAsk(NoProvider);

        return false;
    }

    private ImageRef AddWrite(in RenderFrame frame, in ImageKey key, Size viewSize, bool isStoring)
    {
        if (!TryAddImage(frame, key, out int index) || Gpu is not { } gpu)
            return ImageRef.None;

        ref Image image = ref CollectionsMarshal.AsSpan(_images)[index];
        if (image.Texture.IsNone)
        {
            TextureDescription description = new(key.Handle, viewSize.Width, viewSize.Height, key.Format)
            {
                Kind = key.LayerCount > 1 ? TextureKind.Texture3D : TextureKind.Texture2D,
                Depth = key.LayerCount,
            };
            Result<GpuTexture> texture = gpu.TryGetTransientTexture(description, _view);
            if (!texture.Ok)
            {
                frame.Fail(RenderFailureKind.Resource, "Images were not made", texture.Error);

                return ImageRef.None;
            }

            image = image with { Texture = texture.Value };
        }

        if (image.Writes >= MaxWrites)
        {
            frame.Fail(
                RenderFailureKind.Pass,
                "An image was not written",
                $"{key.Handle.Name} has {MaxWrites} writes already."
            );

            return ImageRef.None;
        }

        uint write = image.Writes + 1;
        image = image with
        {
            Writes = write,
            NotStoring = isStoring ? image.NotStoring : image.NotStoring | (1u << (int)write),
        };

        return new(_table, (uint)(_viewRow + index), write);
    }

    // Gives the index of the key's image in this view, which its first use adds. False when the frame has no image
    // table or no room in it.
    private bool TryAddImage(in RenderFrame frame, in ImageKey key, out int index)
    {
        index = -1;
        if (_imageIndices.TryGetValue(key.Handle, out int found))
        {
            ImageKey held = _images[found].Key;
            if (held != key)
                throw new InvalidOperationException($"The image {key.Handle.Name} is used as {held} and as {key}.");

            index = found;

            return true;
        }

        // The frame's first use of an image gets the frame's image table.
        if (_table.IsNone)
        {
            Result<GpuBuffer> table = Gpu is { } gpu
                ? gpu.TryGetBuffer(
                    new BufferDescription(CoreResources.ImageTable, TableRows * Unsafe.SizeOf<GpuImage>())
                )
                : Result.Failure(NoProvider);
            if (!table.Ok)
            {
                frame.Fail(RenderFailureKind.Resource, "Images were not made", table.Error);

                return false;
            }

            _table = table.Value;
        }

        if (_viewRow + _images.Count >= TableRows)
        {
            frame.Fail(
                RenderFailureKind.Resource,
                "Images were not made",
                $"the frame uses more than {TableRows} images, which the image table holds."
            );

            return false;
        }

        index = _images.Count;
        _imageIndices.Add(key.Handle, index);
        _images.Add(new(key));

        return true;
    }

    // Gives each read of an image the texture that a pass writes, and uploads the view's rows of the image table.
    private void ResolveImages(int passStart, int passCount)
    {
        // The write that runs first is the first in the order of the passes, and of the uses of one pass.
        Span<Image> images = CollectionsMarshal.AsSpan(_images);
        for (int i = passStart; i < passStart + passCount; i++)
        {
            // A pass that the provider leaves out writes nothing: the first write that runs is the first of the passes
            // that it keeps, so that no later write blends into memory that nobody wrote.
            bool isLeftOut = Gpu is { } provider && provider.IsLeftOut(_passes[i]);
            foreach (ImageUse use in _passes[i].Images.Span)
            {
                ref Image image = ref images[use.Image];
                if (use.Write == 0 || isLeftOut)
                    continue;

                // A write that stores nothing is never the first.
                uint write = 1u << (int)use.Write;
                if (image.FirstWrite == 0 && (image.NotStoring & write) != 0)
                    continue;

                image =
                    image.FirstWrite > 0
                        ? image with
                        {
                            Earlier = image.Earlier | write,
                        }
                        : image with
                        {
                            FirstWrite = use.Write,
                            FirstWritePass = i,
                        };
            }
        }

        for (int i = passStart; i < passStart + passCount; i++)
        {
            AddImageReads(i);
        }

        _openUses = _uses.Count;

        // The rows go in before every other pass of the view, as a pass of any stage can read them.
        int rowBytes = Unsafe.SizeOf<GpuImage>();
        int bytes = _images.Count * rowBytes;
        GpuUpload upload = Gpu is { } gpu ? gpu.Stage(_table, bytes) : default;
        if (upload.Buffer.IsNone)
        {
            State.FailUpload(true);

            return;
        }

        Span<GpuImage> rows = MemoryMarshal.Cast<byte, GpuImage>(upload.Bytes[..bytes]);
        for (int i = 0; i < rows.Length; i++)
        {
            Image image = _images[i];
            uint texture = image.FirstWrite > 0 ? image.Texture.Id : 0;
            rows[i] = new(image.Key.Default, texture, image.FirstWrite, (uint)image.Key.LayerCount, image.Earlier);
        }

        Begin(new() { Name = "Image table", Stage = RenderStage.Prepare });
        AddUse(GetUse(_table, GpuAccess.CopyDestination));
        Add(
            new()
            {
                Kind = GpuCommandKind.CopyBuffer,
                Id = upload.Buffer.Id,
                Offset = upload.Offset,
                Id2 = _table.Id,
                Offset2 = (ulong)(_viewRow * rowBytes),
                Size = (ulong)bytes,
            }
        );
        InsertPass(passStart);
    }

    // Adds the texture of each image that the pass at the index reads to the uses of the pass. A read of an image that
    // no pass writes uses no texture, and its shader reads the default.
    private void AddImageReads(int index)
    {
        GpuPass pass = _passes[index];
        int start = _uses.Count;
        foreach (ImageUse use in pass.Images.Span)
        {
            Image image = _images[use.Image];
            if (use.Write > 0 || image.FirstWrite == 0)
                continue;

            if (index < image.FirstWritePass)
            {
                State.Fail(
                    RenderFailureKind.Pass,
                    "An image is read before a pass writes it",
                    $"{pass.Name} reads {image.Key.Handle.Name}, which a later pass writes."
                );
            }

            if (_uses.Count == start)
                pass.Uses.Span.CopyTo(_uses.Append(pass.Uses.Length));

            GpuUse read = GetUse(image.Texture, GpuAccess.ShaderRead);
            if (!_uses.GetFrom(start).Span.Contains(read))
                _uses.Add(read);
        }

        if (_uses.Count > start)
            _passes[index] = pass with { Uses = _uses.GetFrom(start) };
    }

    private void Begin(in GpuPass pass)
    {
        EndOpenPass();
        _pass = pass;
        _isPassOpen = true;
    }

    // Ends the open transfer pass, or leaves out a compute or draw pass that a gem never ended.
    private void EndOpenPass()
    {
        if (!_isPassOpen)
            return;

        if (_pass.Kind == GpuPassKind.Transfer)
        {
            EndPass();

            return;
        }

        // The gem forgot to end the pass: the other gems' passes still draw.
        if (_loggedNeverEnded.Add(_pass.Name))
            _log.Error($"The pass {_pass.Name} was never ended, so it is left out of the frame.");

        LeaveOutOpenPass();
    }

    // Inserts the open pass, with its uses and commands, at index at of this view's passes.
    private void InsertPass(int at)
    {
        _passes.Insert(
            at,
            _pass with
            {
                Uses = _uses.GetFrom(_openUses),
                Commands = _commands.GetFrom(_openCommands),
                Images = _imageUses.GetFrom(_openImageUses),
            }
        );
        _openUses = _uses.Count;
        _openCommands = _commands.Count;
        _openImageUses = _imageUses.Count;
        _isPassOpen = false;
    }

    // A pass's barriers come before all its commands, so a use that conflicts with the open pass starts a new one.
    private void UseInTransfer(in GpuUse use, RenderStage stage)
    {
        bool isUsedOtherwise = false;
        if (_isPassOpen && _pass.Kind == GpuPassKind.Transfer)
        {
            foreach (GpuUse held in _uses.GetFrom(_openUses).Span)
            {
                bool isSame =
                    held.Id == use.Id
                    && held.IsTexture == use.IsTexture
                    && (held.Level == use.Level || held.Level < 0 || use.Level < 0);
                bool isWrittenAgain = use.Access == GpuAccess.CopyDestination && use.IsTexture;
                isUsedOtherwise |= isSame && (held.Access != use.Access || isWrittenAgain);
            }
        }

        if (isUsedOtherwise)
            EndPass();

        if (!_isPassOpen || _pass.Kind != GpuPassKind.Transfer || _pass.Stage != stage)
            Begin(new() { Name = "Transfers", Stage = stage });

        AddUse(use);
    }

    // Leaves out a use of None, and a use that the pass holds already.
    private void AddUse(in GpuUse use)
    {
        ThrowIfNotInPass();
        if (use.Id != 0 && !_uses.GetFrom(_openUses).Span.Contains(use))
            _uses.Add(use);
    }

    // A pass with no declared write most likely writes through a heap id, and the graph cannot order its readers.
    [Conditional("DEBUG")]
    private void WarnIfWritesNothing(in GpuPass pass)
    {
        if (pass.Kind == GpuPassKind.Transfer)
            return;

        foreach (GpuUse use in _uses.GetFrom(_openUses).Span)
        {
            if (use.Access.IsWrite())
                return;
        }

        if (_loggedWritesNothing.Add(pass.Name))
            _log.Warn($"{pass.Name} writes nothing it declares.");
    }

    private void ThrowIfNotInPass()
    {
        if (!_isPassOpen)
            throw new InvalidOperationException("No pass has begun.");
    }

    // An image of the view: its key, its texture once a pass is given it to write, how many writes were given, and
    // the write that runs first with its index in the view's passes.
    private readonly record struct Image(ImageKey Key)
    {
        public GpuTexture Texture { get; init; }

        public uint Writes { get; init; }

        public uint FirstWrite { get; init; }

        public int FirstWritePass { get; init; }

        // A bit for each write, by its number, that stores nothing (RenderGraph.ReadEarlier).
        public uint NotStoring { get; init; }

        // A bit for each write, by its number, that runs after the write that runs first.
        public uint Earlier { get; init; }
    }

    private readonly record struct ViewPasses(int PassStart, int PassCount, int ImageStart, int ImageCount, int Row);
}

/// <summary>
/// The row of an image in the render graph's table: the twin of <c>GpuImage</c> in <c>Core/Heap.slang</c>.
/// </summary>
/// <param name="Default">What a read gives when <paramref name="Texture"/> is 0.</param>
/// <param name="Texture">The image's texture, or 0 when no pass writes it in the frame.</param>
/// <param name="FirstWrite">The number of the write that runs first, which overwrites the image.</param>
/// <param name="Layers">The image's layers. More than one is a 3D texture.</param>
/// <param name="Earlier">A bit for each write, by its number, that runs after the write that runs first.</param>
[StructLayout(LayoutKind.Sequential, Pack = 4, Size = 32)]
internal readonly record struct GpuImage(Vector4 Default, uint Texture, uint FirstWrite, uint Layers, uint Earlier);
