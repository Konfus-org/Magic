using System.Diagnostics;
using System.Drawing;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Magic.Debugging;
using Magic.Media;
using Magic.Utils;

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
/// A gem shares an image of each view with other gems through an <see cref="ImageKey"/>: <see cref="Write"/> and
/// <see cref="Read"/> give it to a pass.
/// </para>
/// <para>
/// Each method's parameters show which fields of a <see cref="GpuCommand"/> its kind reads. A gem that cannot record a
/// part of its frame tells <see cref="RenderFrame.Fail"/> and goes on. Use it only on the render thread.
/// </para>
/// </remarks>
public sealed class RenderGraph
{
    // The rows of the image table: one for each image of each view of the frame.
    private const int TableRows = 256;

    // The most writes of one image in a view: a bit of a uint for each, from 1.
    private const uint MaxWrites = 31;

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

    // The images of this view, in the order of their first use, and the index of each by its key's name.
    private readonly List<Image> _images = [];

    private readonly Dictionary<string, int> _imageIndices = [];

    // The passes that MoveWritesBeforeReads moves together: a write of an image and the passes it needs before it.
    private readonly List<int> _moved = [];

    // The image uses of the frame's passes. The open pass's image uses start at _openImageUses.
    private readonly FrameList<ImageUse> _imageUses = new();

    private GpuPass? _pass;

    private int _openUses;

    private int _openCommands;

    private int _openImageUses;

    // The buffer that holds a row for each image of the frame. None until a pass of the frame uses an image.
    private GpuBuffer _table;

    // The view whose passes the gems record, from 0 in each frame, and its first row in the image table.
    private int _view;

    private int _viewRow;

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
    /// Gets the image of <paramref name="key"/> in this view for a pass to read. Declare it on the pass with
    /// <see cref="ComputePass.Reads(in ImageRef)"/> or <see cref="DrawPass.Reads(in ImageRef)"/>.
    /// </summary>
    /// <remarks>
    /// It makes nothing. While no pass of the view writes the image, a shader's read of it gives the key's default. The
    /// passes that write the image run before the passes that read it: they record in an earlier stage, or in the same
    /// stage, where the graph moves them before the reads, with the passes of the stage that they need, such as the
    /// pass that writes a texture they read.
    /// </remarks>
    /// <returns>None when the frame has no room for the image, which it tells <see cref="RenderFrame.Fail"/>.</returns>
    /// <exception cref="InvalidOperationException">
    /// Another key with the same name is in use in the view.
    /// </exception>
    public ImageRef Read(in ImageKey key)
    {
        int image = FindImage(key);

        return image < 0 ? ImageRef.None : new(_table, (uint)(_viewRow + image), 0);
    }

    /// <summary>
    /// Gets the image of <paramref name="key"/> in this view for a pass to write, at the key's size of
    /// <paramref name="view"/>, the view's size in pixels. Declare it on the pass with
    /// <see cref="ComputePass.Writes(in ImageRef)"/>.
    /// </summary>
    /// <remarks>
    /// The first write makes the image as a transient texture. The write that runs first in the view overwrites it, and
    /// each later write multiplies into it. Two writes run in the order of their stages, and in the order recorded in
    /// one stage.
    /// </remarks>
    /// <returns>
    /// None when the image cannot be made or the frame has no room for it, which it tells
    /// <see cref="RenderFrame.Fail"/>.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// Another key with the same name is in use in the view.
    /// </exception>
    public ImageRef Write(in ImageKey key, Size view) => AddWrite(key, view, true);

    /// <summary>
    /// Gets the image of <paramref name="key"/> in this view for a pass that reads what the writes before it left, at
    /// the key's size of <paramref name="view"/>. Its shader reads them with <c>LoadEarlier</c> and stores nothing.
    /// Declare it on the pass with <see cref="ComputePass.Writes(in ImageRef)"/>.
    /// </summary>
    /// <remarks>
    /// The pass runs among the writes of the image, in the order of its stage and of its recording, as a write does:
    /// after the writes of earlier stages, and before the passes that read the image. It is never the write that
    /// overwrites the image, so the next write multiplies into what the earlier writes left. Where no write ran
    /// before it, <c>LoadEarlier</c> gives the key's default.
    /// </remarks>
    /// <returns>
    /// None when the image cannot be made or the frame has no room for it, which it tells
    /// <see cref="RenderFrame.Fail"/>.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// Another key with the same name is in use in the view.
    /// </exception>
    public ImageRef ReadEarlier(in ImageKey key, Size view) => AddWrite(key, view, false);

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
        _imageUses.Clear();
        _openUses = 0;
        _openCommands = 0;
        _openImageUses = 0;
        _table = GpuBuffer.None;
        _view = 0;
        _viewRow = 0;

        return commands;
    }

    // Puts this view's passes into batches after those of the views before. Core calls it between two views.
    internal void OrderPasses()
    {
        EndOpenPass();
        if (_images.Count > 0)
            ResolveImages();

        _batches.Order(CollectionsMarshal.AsSpan(_passes), _ordered, _batchStarts);
        _passes.Clear();
        _viewRow += _images.Count;
        _images.Clear();
        _imageIndices.Clear();
        _view++;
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

        InsertPass(at);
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

    // A read uses the image's texture only if a pass writes it, which the graph knows when it orders the view.
    internal void Use(in ImageRef image, bool isWrite)
    {
        if (image.IsNone)
            return;

        int index = (int)image.Slot - _viewRow;
        if (image.Table != _table || index < 0 || index >= _images.Count)
            throw new ArgumentException("The image is not one of this view's.", nameof(image));

        if ((image.Write > 0) != isWrite)
            throw new ArgumentException(
                isWrite ? "The image was given to read, not to write." : "The image was given to write, not to read.",
                nameof(image)
            );

        Use(_table, GpuAccess.ShaderRead);
        if (isWrite)
            Use(_images[index].Texture, GpuAccess.ShaderWrite);

        _imageUses.Add(new(index, image.Write));
    }

    // Leaves out the open compute or draw pass of a gem that threw. Its failure is already told.
    internal void LeaveOutOpenPass()
    {
        if (_pass is not { Kind: not GpuPassKind.Transfer })
            return;

        _uses.RemoveFrom(_openUses);
        _commands.RemoveFrom(_openCommands);
        _imageUses.RemoveFrom(_openImageUses);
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

    private static TextureDescription GetDescription(in ImageKey key, Size view) =>
        new(key.Name, view.Width, view.Height, key.Format)
        {
            Kind = key.Layers > 1 ? TextureKind.Texture3D : TextureKind.Texture2D,
            Depth = key.Layers,
        };

    // Whether two passes use one resource, at one level, and one of them writes it.
    private static bool IsSharing(ReadOnlySpan<GpuUse> first, ReadOnlySpan<GpuUse> second)
    {
        foreach (GpuUse a in first)
        {
            foreach (GpuUse b in second)
            {
                if (
                    a.Id == b.Id
                    && a.IsTexture == b.IsTexture
                    && (a.Level == b.Level || a.Level < 0 || b.Level < 0)
                    && (IsWrite(a.Access) || IsWrite(b.Access))
                )
                    return true;
            }
        }

        return false;
    }

    private static bool IsRead(ReadOnlySpan<ImageUse> uses, int image) => uses.Contains(new ImageUse(image, 0));

    private ImageRef AddWrite(in ImageKey key, Size view, bool isStoring)
    {
        int index = FindImage(key);
        if (index < 0 || Gpu is not { } gpu)
            return ImageRef.None;

        ref Image image = ref CollectionsMarshal.AsSpan(_images)[index];
        if (image.Texture.IsNone)
        {
            Result<GpuTexture> texture = gpu.GetTransientTexture(GetDescription(key, view), _view);
            if (!texture.Ok)
            {
                Rendering?.Fail(RenderFailure.Resource, "Images are not made", texture.Error);
                return ImageRef.None;
            }

            image = image with { Texture = texture.Value };
        }

        if (image.Writes >= MaxWrites)
        {
            Rendering?.Fail(
                RenderFailure.Pass,
                "An image is not written",
                $"{key.Name} has {MaxWrites} writes already."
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

    // The index of the key's image in this view, added on its first use. -1 when the frame has no image table or no
    // room in it.
    private int FindImage(in ImageKey key)
    {
        if (_imageIndices.TryGetValue(key.Name, out int found))
        {
            ImageKey held = _images[found].Key;
            if (held != key)
                throw new InvalidOperationException($"The image {key.Name} is used as {held} and as {key}.");

            return found;
        }

        if (!HasTable())
            return -1;

        if (_viewRow + _images.Count >= TableRows)
        {
            Rendering?.Fail(
                RenderFailure.Resource,
                "Images are not made",
                $"the frame uses more than {TableRows} images, which the image table holds."
            );
            return -1;
        }

        _imageIndices.Add(key.Name, _images.Count);
        _images.Add(new(key));

        return _images.Count - 1;
    }

    // Gets the frame's image table on the frame's first use of an image.
    private bool HasTable()
    {
        if (!_table.IsNone)
            return true;

        Result<GpuBuffer> table = Gpu is { } gpu
            ? gpu.GetBuffer(new BufferDescription("Image table", TableRows * Unsafe.SizeOf<ImageRow>()))
            : Result.Failure("there is no GPU provider.");
        if (!table.Ok)
        {
            Rendering?.Fail(RenderFailure.Resource, "Images are not made", table.Error);
            return false;
        }

        _table = table.Value;

        return true;
    }

    // Moves the writes of each image before its reads, gives each read the texture that a pass writes, and uploads
    // the view's rows of the image table.
    private void ResolveImages()
    {
        MoveWritesBeforeReads();
        FindFirstWrites();
        AddReadsOfWritten();
        UploadRows();
    }

    // A pass that writes an image goes before the first pass of its stage, recorded before it, that reads the image.
    // The passes between them that it needs, such as the pass that writes a texture it reads, go with it in their
    // order. The passes of a stage keep their order otherwise.
    private void MoveWritesBeforeReads()
    {
        for (int i = 1; i < _passes.Count; i++)
        {
            GpuPass pass = _passes[i];
            int to = i;
            foreach (ImageUse use in pass.Images.Span)
            {
                if (use.Write == 0)
                    continue;

                for (int j = 0; j < to; j++)
                {
                    if (_passes[j].Stage == pass.Stage && IsRead(_passes[j].Images.Span, use.Image))
                    {
                        to = j;
                        break;
                    }
                }
            }

            if (to == i)
                continue;

            if (!CollectMoved(to, i))
            {
                Rendering?.Fail(
                    RenderFailure.Pass,
                    "An image is read before a pass writes it",
                    $"{_passes[to].Name} reads an image that {pass.Name} writes, and {pass.Name} needs what {_passes[to].Name} writes."
                );

                continue;
            }

            // The moved passes keep their order, before the read; the others keep theirs, after the moved ones.
            for (int k = 0; k < _moved.Count; k++)
            {
                GpuPass moved = _passes[_moved[k]];
                _passes.RemoveAt(_moved[k]);
                _passes.Insert(to + k, moved);
            }
        }
    }

    // Collects into _moved, in their order, the pass at `from` and the passes after `to` that it needs before it: each
    // pass that a collected pass shares a resource with, and one of the two writes it. False when a collected pass
    // needs the pass at `to` too.
    private bool CollectMoved(int to, int from)
    {
        _moved.Clear();
        _moved.Add(from);
        for (int k = from - 1; k > to; k--)
        {
            ReadOnlySpan<GpuUse> uses = _passes[k].Uses.Span;
            foreach (int moved in _moved)
            {
                if (IsSharing(_passes[moved].Uses.Span, uses))
                {
                    _moved.Add(k);
                    break;
                }
            }
        }

        ReadOnlySpan<GpuUse> read = _passes[to].Uses.Span;
        foreach (int moved in _moved)
        {
            if (IsSharing(_passes[moved].Uses.Span, read))
                return false;
        }

        _moved.Reverse();

        return true;
    }

    // The write that runs first is the first in the order of the passes, and of the uses of one pass.
    private void FindFirstWrites()
    {
        Span<Image> images = CollectionsMarshal.AsSpan(_images);
        for (int i = 0; i < _passes.Count; i++)
        {
            foreach (ImageUse use in _passes[i].Images.Span)
            {
                ref Image image = ref images[use.Image];
                if (use.Write == 0)
                    continue;

                if (image.FirstWrite > 0)
                    image = image with { Earlier = image.Earlier | (1u << (int)use.Write) };
                else if ((image.NotStoring & (1u << (int)use.Write)) == 0)
                    image = image with { FirstWrite = use.Write, FirstWritePass = i };
            }
        }
    }

    // A read of an image that no pass writes uses no texture, and its shader reads the default.
    private void AddReadsOfWritten()
    {
        for (int i = 0; i < _passes.Count; i++)
        {
            GpuPass pass = _passes[i];
            int start = _uses.Count;
            foreach (ImageUse use in pass.Images.Span)
            {
                Image image = _images[use.Image];
                if (use.Write > 0 || image.FirstWrite == 0)
                    continue;

                if (i < image.FirstWritePass)
                    Rendering?.Fail(
                        RenderFailure.Pass,
                        "An image is read before a pass writes it",
                        $"{pass.Name} reads {image.Key.Name}, which a pass of a later stage writes."
                    );

                if (_uses.Count == start)
                    pass.Uses.Span.CopyTo(_uses.Append(pass.Uses.Length));

                GpuUse read = GetUse(image.Texture, GpuAccess.ShaderRead);
                if (!_uses.GetFrom(start).Span.Contains(read))
                    _uses.Add(read);
            }

            if (_uses.Count > start)
                _passes[i] = pass with { Uses = _uses.GetFrom(start) };
        }

        _openUses = _uses.Count;
    }

    // The rows go in before every other pass of the view, as a pass of any stage can read them.
    private void UploadRows()
    {
        int rowBytes = Unsafe.SizeOf<ImageRow>();
        int bytes = _images.Count * rowBytes;
        GpuUpload upload = BeginUpload(bytes);
        if (upload.Buffer.IsNone)
            return;

        Span<ImageRow> rows = MemoryMarshal.Cast<byte, ImageRow>(upload.Bytes[..bytes]);
        for (int i = 0; i < rows.Length; i++)
        {
            Image image = _images[i];
            uint texture = image.FirstWrite > 0 ? image.Texture.Id : 0;
            rows[i] = new(image.Key.Default, texture, image.FirstWrite, (uint)image.Key.Layers, image.Earlier);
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
        InsertPass(0);
    }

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

    // Inserts the open pass, with its uses and commands, at index at of this view's passes.
    private void InsertPass(int at)
    {
        _passes.Insert(
            at,
            _pass.GetValueOrDefault() with
            {
                Uses = _uses.GetFrom(_openUses),
                Commands = _commands.GetFrom(_openCommands),
                Images = _imageUses.GetFrom(_openImageUses),
            }
        );
        _openUses = _uses.Count;
        _openCommands = _commands.Count;
        _openImageUses = _imageUses.Count;
        _pass = null;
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

    /// <summary>
    /// An image of the view: its key, its texture once a pass is given it to write, how many writes were given, and
    /// the write that runs first with its index in the view's passes.
    /// </summary>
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
}
