using System.Diagnostics;
using System.Drawing;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Magic.Debugging;
using Magic.Media;

namespace Magic.Graphics;

/// <summary>
/// A frame's passes as data: compute and draw passes, and transfers that the graph gathers into passes of their own.
/// </summary>
/// <remarks>
/// <para>
/// Core holds one graph. Each gem's step records into it, and Core gives the result of <see cref="Finish"/> to
/// <see cref="IGraphicsApi.Present"/>. Transfers are uploads, clears, blits and readbacks.
/// </para>
/// <para>
/// Each method's parameters show which fields of a <see cref="GpuCommand"/> its kind reads. A gem that cannot record a
/// part of its frame tells <see cref="RenderFrame.Fail"/> and goes on. Use it only on the render thread.
/// </para>
/// </remarks>
public sealed class RenderGraph
{
    // This view's passes in stage order, and in the order recorded inside a stage.
    private readonly List<GpuPass> _passes = [];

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
    private readonly HashSet<string> _warnedWritesNothing = [];

    private GpuPass? _pass;

    private int _openUses;

    private int _openCommands;

    // The GPU provider whose upload ring the graph uses. Null while no gem provides the GPU.
    internal IGraphicsApi? Gpu { get; set; }

    // The gems' steps, which keep what failed in the frame.
    internal Rendering? Rendering { get; set; }

    /// <summary>
    /// Begins a compute pass that runs <paramref name="shader"/> with <paramref name="constants"/>. A dispatch ends it.
    /// </summary>
    /// <remarks>
    /// Declare what it reads and writes on the returned pass, then dispatch. The frame leaves the pass out while the
    /// shader is not built.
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
        PushConstants(constants);

        return new ComputePass(this);
    }

    /// <summary>
    /// Begins a draw pass with <paramref name="shaders"/> into <paramref name="targets"/>. A draw ends it.
    /// </summary>
    /// <remarks>
    /// Declare what it reads on the returned pass, then draw. The frame leaves the pass out while the shaders are not
    /// built.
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
        foreach (GpuTarget color in targets.Colors)
        {
            Use(color.Texture, GpuAccess.ColorTarget, color.Level);
        }

        if (targets.Depth is { } depth)
            Use(depth.Texture, GpuAccess.DepthTarget, depth.Level);

        PushConstants(constants);

        return new DrawPass(this);
    }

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
    /// span and tells <see cref="RenderFrame.Fail"/>, and the caller keeps the rows as not sent.
    /// </remarks>
    public Span<T> Upload<T>(GpuBuffer to, int rows, ulong offset = 0)
        where T : unmanaged
    {
        if (rows == 0)
            return [];

        int bytes = rows * Unsafe.SizeOf<T>();
        GpuUpload upload = BeginUpload(bytes);
        if (upload.Buffer.IsNone)
            return [];

        UseInTransfer(GetUse(to, GpuAccess.CopyDestination), RenderStage.Prepare);
        Add(
            new()
            {
                Kind = GpuCommandKind.CopyBuffer,
                Id = upload.Buffer.Id,
                Offset = upload.Offset,
                Id2 = to.Id,
                Offset2 = offset,
                Size = (ulong)bytes,
            }
        );

        return MemoryMarshal.Cast<byte, T>(upload.Bytes[..bytes]);
    }

    /// <summary>
    /// Copies <paramref name="pixels"/>, a whole level of the first layer tightly packed, into <paramref name="to"/>'s
    /// <paramref name="level"/>.
    /// </summary>
    /// <remarks>
    /// It stages as <see cref="Upload{T}(GpuBuffer, ReadOnlySpan{T}, ulong)"/> does. The same level filled two times in
    /// a frame gets a pass each.
    /// </remarks>
    /// <returns>
    /// False when the ring has no room. Then nothing is copied, and the caller keeps the pixels as not sent.
    /// </returns>
    public bool Upload(GpuTexture to, ReadOnlySpan<byte> pixels, int level = 0)
    {
        GpuUpload upload = BeginUpload(pixels.Length);
        if (upload.Buffer.IsNone)
            return false;

        UseInTransfer(GetUse(to, GpuAccess.CopyDestination, level), RenderStage.Prepare);
        pixels.CopyTo(upload.Bytes);
        Add(
            new()
            {
                Kind = GpuCommandKind.CopyBufferToTexture,
                Id = upload.Buffer.Id,
                Offset = upload.Offset,
                Id2 = to.Id,
                X = (uint)level,
            }
        );
        return true;
    }

    /// <summary>
    /// Stretches level 0 of <paramref name="from"/> over level 0 of <paramref name="to"/> with
    /// <paramref name="filter"/>. The formats can differ.
    /// </summary>
    public void Blit(GpuTexture from, GpuTexture to, RenderStage stage, TextureFilter filter) =>
        Blit(from, to, default, stage, filter);

    /// <summary>
    /// Level 0 of <paramref name="from"/> stretched over <paramref name="part"/> of level 0 of <paramref name="to"/>,
    /// in pixels from its top left, or over all of it when the part is empty, read with <paramref name="filter"/>; the
    /// formats may differ, in <paramref name="stage"/>.
    /// </summary>
    public void Blit(GpuTexture from, GpuTexture to, Rectangle part, RenderStage stage, TextureFilter filter)
    {
        UseInTransfer(GetUse(from, GpuAccess.CopySource), stage);
        UseInTransfer(GetUse(to, GpuAccess.CopyDestination), stage);
        Add(
            new()
            {
                Kind = GpuCommandKind.BlitTexture,
                Id = from.Id,
                Id2 = to.Id,
                X = (uint)filter,
                Offset2 = ((ulong)(uint)part.X << 32) | (uint)part.Y,
                Size = ((ulong)(uint)part.Width << 32) | (uint)part.Height,
            }
        );
    }

    /// <summary>
    /// Copies level 0 of <paramref name="from"/> into level 0 of <paramref name="to"/>, texel for texel, with the bytes
    /// unchanged.
    /// </summary>
    /// <remarks>
    /// The two textures have the same size, and formats with texels of the same size. No colour is converted, so a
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
    /// Copies level 0 of the first layer of <paramref name="from"/>, tightly packed, into the
    /// <see cref="BufferUsages.Readback"/> buffer <paramref name="into"/>.
    /// </summary>
    /// <remarks>
    /// The host can read the buffer after the frame finishes on the GPU.
    /// </remarks>
    public void ReadBack(GpuTexture from, GpuBuffer into, RenderStage stage)
    {
        UseInTransfer(GetUse(from, GpuAccess.CopySource), stage);
        UseInTransfer(GetUse(into, GpuAccess.CopyDestination), stage);
        Add(
            new()
            {
                Kind = GpuCommandKind.CopyTextureToBuffer,
                Id = from.Id,
                Id2 = into.Id,
            }
        );
        UseInTransfer(GetUse(into, GpuAccess.HostRead), stage);
    }

    /// <summary>
    /// Lets the host read what the passes before wrote into <paramref name="buffer"/>, a
    /// <see cref="BufferUsages.Readback"/> buffer that shaders write, after the frame finishes on the GPU.
    /// </summary>
    public void ReadBack(GpuBuffer buffer, RenderStage stage) =>
        UseInTransfer(GetUse(buffer, GpuAccess.HostRead), stage);

    /// <summary>
    /// Sets each byte of <paramref name="buffer"/> to 0, in a transfer pass of its own.
    /// </summary>
    public void Clear(GpuBuffer buffer)
    {
        Begin(new() { Name = "Transfers", Stage = RenderStage.Prepare });
        AddUse(GetUse(buffer, GpuAccess.CopyDestination));
        Add(new() { Kind = GpuCommandKind.FillBuffer, Id = buffer.Id });
        EndPass();
    }

    // Takes the frame's passes and empties the graph. A compute or draw pass that was never ended is left out.
    internal GpuCommands Finish()
    {
        OrderPasses();

        // The lists keep their arrays, so the commands hold until the next frame writes over them.
        GpuCommands commands = new(_ordered.Memory, _batchStarts.Memory);
        _ordered.Clear();
        _batchStarts.Clear();
        _uses.Clear();
        _commands.Clear();
        _openUses = 0;
        _openCommands = 0;

        return commands;
    }

    // Puts this view's passes into batches after those of the views before. Core calls it between two views.
    internal void OrderPasses()
    {
        EndOpenPass();
        _batches.Order(CollectionsMarshal.AsSpan(_passes), _ordered, _batchStarts);
        _passes.Clear();
    }

    internal void EndPass()
    {
        ThrowIfNotInPass();
        GpuPass pass = _pass.GetValueOrDefault();
        WarnIfWritesNothing(pass);

        // The pass goes after the last pass of its stage or of an earlier stage, so the passes stay in stage order.
        int at = _passes.Count;
        while (at > 0 && _passes[at - 1].Stage.Order > pass.Stage.Order)
        {
            at--;
        }

        _passes.Insert(at, pass with { Uses = _uses.GetFrom(_openUses), Commands = _commands.GetFrom(_openCommands) });
        _openUses = _uses.Count;
        _openCommands = _commands.Count;
        _pass = null;
    }

    internal void Add(in GpuCommand command)
    {
        ThrowIfNotInPass();
        _commands.Add(command);
    }

    internal void PushConstants(in GpuConstants constants) =>
        Add(new() { Kind = GpuCommandKind.PushConstants, Constants = constants });

    internal void Use(GpuResource resource, GpuAccess access, int level = -1) =>
        AddUse(GetUse(resource, access, level));

    internal void Use(scoped ReadOnlySpan<GpuResource> resources, GpuAccess access)
    {
        foreach (GpuResource resource in resources)
        {
            Use(resource, access);
        }
    }

    // Leaves out the open compute or draw pass of a gem that threw. Its failure is already told.
    internal void LeaveOutOpenPass()
    {
        if (_pass is not { Kind: not GpuPassKind.Transfer })
            return;

        _uses.RemoveFrom(_openUses);
        _commands.RemoveFrom(_openCommands);
        _pass = null;
    }

    private static bool IsWrite(GpuAccess access) =>
        access is GpuAccess.ShaderWrite or GpuAccess.ColorTarget or GpuAccess.DepthTarget or GpuAccess.CopyDestination;

    private static bool IsWork(GpuCommandKind kind) =>
        kind
            is GpuCommandKind.Dispatch
                or GpuCommandKind.DispatchThreads
                or GpuCommandKind.DispatchIndirect
                or GpuCommandKind.DrawIndexed
                or GpuCommandKind.DrawIndirectCount
                or GpuCommandKind.DrawIndexedIndirectCount;

    private static GpuUse GetUse(GpuResource resource, GpuAccess access, int level = -1) =>
        new()
        {
            Id = resource.Id,
            IsTexture = resource.IsTexture,
            Access = access,
            Level = level,
        };

    // With no room or no GPU provider, it gives none and tells the upload as failed.
    private GpuUpload BeginUpload(int bytes)
    {
        GpuUpload upload = Gpu is { } gpu ? gpu.BeginUpload(bytes) : default;
        if (upload.Buffer.IsNone)
            Rendering?.Fail(
                RenderFailure.Resource,
                "Uploads are dropped",
                "the GPU provider has no room to stage them, or there is no provider."
            );

        return upload;
    }

    private void Begin(in GpuPass pass)
    {
        EndOpenPass();
        _pass = pass;
    }

    // Ends the open transfer pass, or leaves out a compute or draw pass that a gem never ended.
    private void EndOpenPass()
    {
        if (_pass is not { } open)
            return;

        if (open.Kind == GpuPassKind.Transfer)
        {
            EndPass();
            return;
        }

        // The gem forgot to end the pass: the other gems' passes still draw.
        Log.Error($"The pass {open.Name} was never ended, so it is left out of the frame.");
        LeaveOutOpenPass();
    }

    private void BeginTransfer(RenderStage stage)
    {
        if (_pass is not { Kind: GpuPassKind.Transfer } open || open.Stage != stage)
            Begin(new() { Name = "Transfers", Stage = stage });
    }

    // A pass's barriers come before all its commands, so a use that conflicts with the open pass starts a new one.
    private void UseInTransfer(in GpuUse use, RenderStage stage)
    {
        if (_pass is { Kind: GpuPassKind.Transfer } && IsUsedOtherwise(use))
            EndPass();

        BeginTransfer(stage);
        AddUse(use);
    }

    private bool IsUsedOtherwise(in GpuUse use)
    {
        foreach (GpuUse held in _uses.GetFrom(_openUses).Span)
        {
            bool isSame =
                held.Id == use.Id
                && held.IsTexture == use.IsTexture
                && (held.Level == use.Level || held.Level < 0 || use.Level < 0);
            bool isWrittenAgain = use.Access == GpuAccess.CopyDestination && use.IsTexture;
            if (isSame && (held.Access != use.Access || isWrittenAgain))
                return true;
        }

        return false;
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

        bool isWorking = false;
        foreach (GpuCommand command in _commands.GetFrom(_openCommands).Span)
        {
            isWorking |= IsWork(command.Kind);
        }

        if (!isWorking)
            return;

        foreach (GpuUse use in _uses.GetFrom(_openUses).Span)
        {
            if (IsWrite(use.Access))
                return;
        }

        if (_warnedWritesNothing.Add(pass.Name))
            Log.Warn($"{pass.Name} writes nothing it declares.");
    }

    private void ThrowIfNotInPass()
    {
        if (_pass is null)
            throw new InvalidOperationException("No pass has begun.");
    }
}
