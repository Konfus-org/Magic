using Magic.Debugging;
using Magic.Graphics.Api;
using Magic.Utils;
using Magic.VulkanGraphics.Device;
using Magic.VulkanGraphics.Frames;
using Magic.VulkanGraphics.Memory;
using Vortice.Vulkan;

namespace Magic.VulkanGraphics.Heap;

/// <summary>
/// Keeps the transient textures: textures that live inside one frame and share one block of memory.
/// </summary>
/// <remarks>
/// <para>
/// A transient texture has one heap id for each frame in flight, so a gem can write the id into its constants when it
/// asks. Its image is placed in the block when the frame is presented, from the lifetimes of the frame's passes. A
/// frame's ids are not used by the other frames in flight, so their images and descriptors can change after the
/// frame's fence.
/// </para>
/// <para>
/// The placement is the one of Ipotrick, "Practical, efficient render graphs", 2026
/// (https://ipotrick.github.io/site/blogs/practical-efficient-rendergraphs/): the longest lifetimes first, each at
/// the lowest offset where no texture whose lifetime overlaps it is. Two textures whose lifetimes do not overlap share
/// memory.
/// </para>
/// <para>
/// A texture is placed by its held lifetime: the union of its lifetimes in each frame since it was made. The passes of
/// a frame change from one frame to the next, as views update in turns, and a placement by each frame's own lifetimes
/// moved the textures each frame, which made their images again. So each texture that lives is placed, also when the
/// frame does not ask for it, and a held lifetime only grows: the placement settles, and changes only when a texture is
/// made or destroyed, or a held lifetime grows.
/// </para>
/// </remarks>
internal sealed class VulkanTransients(
    VulkanDevice device,
    VulkanTextures textures,
    VulkanAllocator allocator,
    VulkanHeap heap,
    Log log
) : Disposable
{
    // The frames in a row that a transient texture can go unused before it is destroyed.
    private const int UnusedFrames = 3;

    // The bytes that a block's size is rounded up to: 1 MiB.
    private const ulong BlockGranularity = 1 << 20;

    // The frames in a row whose need stays at or below three quarters of the block before the block shrinks to the
    // largest need of those frames.
    private const int ShrinkFrames = 300;

    private readonly Dictionary<ResourceHandle<GpuTexture>, Transient> _named = [];

    // The transient asked for under each heap id of the current frame.
    private readonly Dictionary<uint, Transient> _byId = [];

    // The transients that the current frame asked for.
    private readonly List<Transient> _asked = [];

    // Each transient that lives, in the order of the placement.
    private readonly List<Transient> _placed = [];

    // The ids of the asked transients that have no memory this frame.
    private readonly HashSet<uint> _missing = [];

    private VulkanMemoryBlock? _block;

    // The frames in a row whose need stayed at or below three quarters of the block, and the largest need of them.
    private (int Frames, ulong Bytes) _small;

    private bool _hasLoggedNoMemory;

    // Whether a transient was made or destroyed, or a held lifetime grew, since the last placement.
    private bool _isPlacementStale;

    // The bytes that the last placement needs, and the memory types that suit each of its transients.
    private (ulong Bytes, uint Types) _placement;

    // The number of the next transient that is made: it breaks the ties of the placement's order, so the order is the
    // same in each frame.
    private int _nextNumber;

    /// <summary>
    /// Gets the transient texture of the description's resource for frame <paramref name="frameInFlight"/>.
    /// </summary>
    /// <remarks>
    /// The same resource gives the same id in each frame that runs as the same frame in flight. A changed description
    /// makes the texture again, and puts the old one in <paramref name="trash"/>. A frame that asks for one resource
    /// with two descriptions has two textures for one resource, so the second ask fails.
    /// </remarks>
    public Result<GpuTexture> TryGet(
        in TextureDescription description,
        int frameInFlight,
        ulong serial,
        List<Trash> trash
    )
    {
        if (_named.TryGetValue(description.Handle, out Transient? transient) && transient.Description != description)
        {
            if (transient.Asked == serial)
                return Result.Failure(
                    $"the frame asks for two transient textures named {description.Name}: give each its own name."
                );

            Destroy(transient, trash);
            _named.Remove(description.Handle);
            transient = null;
        }

        if (transient is null)
        {
            transient = new Transient(description, _nextNumber++);
            _named[description.Handle] = transient;
            _isPlacementStale = true;
        }

        transient.Asked = serial;
        if (transient.Ids[frameInFlight] == 0)
        {
            // The id has no image until the image is placed, and the heap's descriptor is written then. Until then no
            // recorded pass uses the id, as a pass that uses a texture with no memory is left out.
            if (!textures.TryAdd(CreateUnplaced(description), out uint added))
                return Result.Failure(
                    $"the {description.Name} was not made: the heap holds its {VulkanHeap.MaxTextures} textures already."
                );

            transient.Requirements = textures.GetImageRequirements(description);
            transient.Ids[frameInFlight] = added;
        }

        uint id = transient.Ids[frameInFlight];
        if (_byId.TryAdd(id, transient))
            _asked.Add(transient);

        return Result.Success(new GpuTexture(id));
    }

    /// <summary>
    /// Places each transient texture of frame <paramref name="frameInFlight"/> in the block, from its lifetime in the
    /// passes of <paramref name="commands"/> that <paramref name="recordings"/> record, and readies it for its first
    /// use.
    /// </summary>
    /// <remarks>
    /// <para>
    /// It gives false when the frame has no transient texture.
    /// </para>
    /// <para>
    /// The first use of each texture moves it from no access, as its contents do not carry. It waits for the last
    /// uses of the textures that held its memory earlier in the frame. The caller puts a barrier over all work before
    /// the frame's passes, for the frames before that used the block.
    /// </para>
    /// <para>
    /// A texture that gets no memory has no image to use, so each pass that uses it is left out of the recording.
    /// </para>
    /// <para>
    /// A draw pass whose shaders are not built yet still clears its targets, but a compute pass that is not built
    /// writes nothing, so a pass that reads what it writes reads undefined contents, as the first frames of a kept
    /// texture do.
    /// </para>
    /// </remarks>
    public bool Place(in GpuCommands commands, int frameInFlight, Span<Recording> recordings)
    {
        if (_asked.Count == 0)
            return false;

        _isPlacementStale |= FindLifetimes(commands, recordings, _asked, _byId);
        if (_isPlacementStale)
        {
            _placed.Clear();
            _placed.AddRange(_named.Values);
            _placement = PlaceAll(_placed);
            _isPlacementStale = false;
        }

        (ulong bytes, uint types) = _placement;
        _missing.Clear();
        bool hasBlock = HasBlockFor(bytes, types);
        if (hasBlock)
            ShrinkIfLarge(bytes, types);
        else
            hasBlock = TryGrowBlock(AlignUp(bytes, BlockGranularity), types);

        foreach (Transient transient in _asked)
        {
            if (hasBlock && TryBind(transient, frameInFlight))
                SetAliasWait(transient, frameInFlight);
            else
                _missing.Add(transient.Ids[frameInFlight]);
        }

        if (_missing.Count > 0)
            LeaveOutMissing(commands, recordings, _missing);

        // The next frame asks again.
        _asked.Clear();
        _byId.Clear();

        return true;
    }

    /// <summary>
    /// Destroys each transient texture that no frame asked for in the last <see cref="UnusedFrames"/> frames before
    /// frame <paramref name="serial"/>.
    /// </summary>
    public void DestroyUnused(ulong serial, List<Trash> trash)
    {
        foreach ((ResourceHandle<GpuTexture> handle, Transient transient) in _named)
        {
            if (serial - transient.Asked < UnusedFrames)
                continue;

            Destroy(transient, trash);
            _named.Remove(handle);
        }
    }

    /// <summary>
    /// The state of the transient textures, as one sentence for a log: how many there are, how many the last frame
    /// placed, and the size of the block that they share.
    /// </summary>
    public string Describe() =>
        $"{_named.Count} transient textures, {_placed.Count} placed in a block of {_block?.Bytes ?? 0} bytes";

    // Not tracked: the textures are the heap's, and the device is idle by now.
    protected override void OnDispose()
    {
        if (_block is not null)
            allocator.FreeBlock(_block);
    }

    private static bool IsOverlapping(Transient left, Transient right) =>
        left.HeldFirst <= right.HeldLast && right.HeldFirst <= left.HeldLast;

    private static int ComparePlacement(Transient left, Transient right)
    {
        if (left.HeldLast - left.HeldFirst != right.HeldLast - right.HeldFirst)
            return (right.HeldLast - right.HeldFirst).CompareTo(left.HeldLast - left.HeldFirst);

        if (left.Requirements.size != right.Requirements.size)
            return right.Requirements.size.CompareTo(left.Requirements.size);

        return left.Number.CompareTo(right.Number);
    }

    private static ulong AlignUp(ulong value, ulong alignment) => (value + alignment - 1) / alignment * alignment;

    // A texture with no image: a transient's before its frame places it.
    private static VulkanTexture CreateUnplaced(in TextureDescription description) =>
        new()
        {
            Image = VkImage.Null,
            Allocation = null,
            Description = description,
            LevelViews = [],
            Accesses = new GpuAccess[description.LevelCount],
        };

    // Sets the last batch that uses each texture of asked, with the stages and access of that batch, and grows its held
    // lifetime to hold each batch that uses it. True when a held lifetime grew.
    // A texture that no pass uses lives in the first batch alone.
    private static bool FindLifetimes(
        in GpuCommands commands,
        ReadOnlySpan<Recording> recordings,
        List<Transient> asked,
        Dictionary<uint, Transient> byId
    )
    {
        bool isGrown = false;
        foreach (Transient transient in asked)
        {
            transient.Last = -1;
            transient.LastUse = (VkPipelineStageFlags2.None, VkAccessFlags2.None);
        }

        for (int batch = 0; batch < commands.BatchStarts.Length; batch++)
        {
            int first = commands.BatchStarts.Span[batch];
            ReadOnlySpan<GpuPass> passes = commands.GetBatch(batch);
            for (int i = 0; i < passes.Length; i++)
            {
                // A pass that records only its clears uses only its targets.
                bool isClearOnly = recordings[first + i] == Recording.ClearsOnly;
                if (!isClearOnly && recordings[first + i] != Recording.Recorded)
                    continue;

                isGrown |= GrowLifetimes(passes[i], batch, isClearOnly, byId);
            }
        }

        foreach (Transient transient in asked)
        {
            if (transient.Last < 0)
                isGrown |= GrowHeld(transient, 0);
        }

        return isGrown;
    }

    // Adds the uses of a pass of batch to the last use of each texture that it uses, and grows the held lifetime of each
    // to hold the batch. A pass that is only cleared uses only its targets. True when a held lifetime grew.
    private static bool GrowLifetimes(in GpuPass pass, int batch, bool isClearOnly, Dictionary<uint, Transient> byId)
    {
        bool isGrown = false;
        foreach (GpuUse use in pass.Uses.Span)
        {
            if (isClearOnly && use.Access is not (GpuAccess.ColorTarget or GpuAccess.DepthTarget))
                continue;

            if (!use.IsTexture || !byId.TryGetValue(use.Id, out Transient? transient))
                continue;

            (VkPipelineStageFlags2 stages, VkAccessFlags2 access) = use.Access.ToStageAndAccess();
            if (batch > transient.Last)
                transient.LastUse = (VkPipelineStageFlags2.None, VkAccessFlags2.None);

            transient.LastUse = (transient.LastUse.Stages | stages, transient.LastUse.Access | access);
            transient.Last = batch;
            isGrown |= GrowHeld(transient, batch);
        }

        return isGrown;
    }

    // Grows the held lifetime of transient to hold batch. False when it held the batch already.
    private static bool GrowHeld(Transient transient, int batch)
    {
        if (batch >= transient.HeldFirst && batch <= transient.HeldLast)
            return false;

        transient.HeldFirst = Math.Min(transient.HeldFirst, batch);
        transient.HeldLast = Math.Max(transient.HeldLast, batch);

        return true;
    }

    // Sorts the transients of placed, gives each its offset in the block by its held lifetime, and returns the bytes
    // that the placement needs and the memory types that suit all of them.
    private static (ulong Bytes, uint Types) PlaceAll(List<Transient> placed)
    {
        // The longest lifetime first, then the biggest: the sand fills the glass around the stones. The number of each
        // transient breaks a tie, so equal transients keep their order.
        placed.Sort(ComparePlacement);
        ulong bytes = 0;
        uint types = uint.MaxValue;
        for (int i = 0; i < placed.Count; i++)
        {
            Transient transient = placed[i];
            transient.Offset = FindOffset(placed, i);
            bytes = Math.Max(bytes, transient.Offset + transient.Requirements.size);
            types &= transient.Requirements.memoryTypeBits;
        }

        return (bytes, types);
    }

    // The lowest offset, at the texture's alignment, where texture index of the placement overlaps
    // no texture placed before it whose lifetime overlaps its own.
    private static ulong FindOffset(List<Transient> placed, int index)
    {
        Transient transient = placed[index];
        ulong alignment = Math.Max(1, transient.Requirements.alignment);
        ulong size = transient.Requirements.size;

        // Each candidate is the start of the block or the end of a placed texture; the lowest that fits wins.
        ulong best = ulong.MaxValue;
        for (int candidate = -1; candidate < index; candidate++)
        {
            ulong offset =
                candidate < 0 ? 0 : AlignUp(placed[candidate].Offset + placed[candidate].Requirements.size, alignment);
            if (offset < best && Fits(placed, index, offset, size))
                best = offset;
        }

        return best;
    }

    private static bool Fits(List<Transient> placed, int index, ulong offset, ulong size)
    {
        for (int i = 0; i < index; i++)
        {
            ulong start = placed[i].Offset;
            ulong end = start + placed[i].Requirements.size;
            if (IsOverlapping(placed[i], placed[index]) && offset < end && start < offset + size)
                return false;
        }

        return true;
    }

    // Leaves out of the recording each pass that uses a texture of missing, which has no memory.
    private static void LeaveOutMissing(in GpuCommands commands, Span<Recording> recordings, HashSet<uint> missing)
    {
        ReadOnlySpan<GpuPass> passes = commands.Passes.Span;
        for (int i = 0; i < passes.Length; i++)
        {
            if (HasMissing(passes[i], missing))
                recordings[i] = Recording.LeftOut;
        }
    }

    // Whether the pass uses a texture of missing.
    private static bool HasMissing(in GpuPass pass, HashSet<uint> missing)
    {
        foreach (GpuUse use in pass.Uses.Span)
        {
            if (use.IsTexture && missing.Contains(use.Id))
                return true;
        }

        return false;
    }

    // Whether the block holds bytes in a type of types.
    private bool HasBlockFor(ulong bytes, uint types) =>
        _block is not null && _block.Bytes >= bytes && (types & (1u << (int)_block.MemoryType)) != 0;

    // Counts the frames in a row that need three quarters of the block or less, and after
    // ShrinkFrames of them makes the block again at the largest need of those frames. The block, smaller or not, holds
    // the frame.
    private void ShrinkIfLarge(ulong bytes, uint types)
    {
        if (_block is null || bytes > _block.Bytes / 4 * 3)
        {
            _small = (0, 0);

            return;
        }

        _small = (_small.Frames + 1, Math.Max(_small.Bytes, bytes));
        if (_small.Frames < ShrinkFrames)
            return;

        ulong smaller = AlignUp(_small.Bytes, BlockGranularity);
        _small = (0, 0);
        if (smaller >= _block.Bytes)
            return;

        // The smaller block is made first, so that the block before, which holds the frame, stays when it fails.
        Result<VulkanMemoryBlock> block = AllocateBlock(smaller, types);
        if (!block.Ok)
        {
            log.Verbose($"The transient textures' block stays at {_block.Bytes} bytes: {block.Error}");

            return;
        }

        // The smaller block goes in place of the block before, which is freed when the GPU is idle.
        ulong before = _block.Bytes;
        WaitAndUnplace();
        allocator.FreeBlock(_block);
        _block = block.Value;
        log.Verbose($"The transient textures' block went from {before} to {_block.Bytes} bytes.");
    }

    // Makes a block of bytes of a type in types, in place of the block before,
    // which cannot hold the frame. False when it gets no memory.
    // The block before is freed first, so that the new one alone has to fit. A frame needs a bigger block while the
    // world loads, when the view's size changes, and when a frame needs more than the block that a shrink left.
    private bool TryGrowBlock(ulong bytes, uint types)
    {
        if (types == 0)
        {
            LogNoMemory("no memory type suits all of them");

            return false;
        }

        ulong before = _block?.Bytes ?? 0;
        if (_block is not null)
        {
            WaitAndUnplace();
            allocator.FreeBlock(_block);
            _block = null;
        }

        Result<VulkanMemoryBlock> block = AllocateBlock(bytes, types);
        if (!block.Ok)
        {
            LogNoMemory(block.Error);

            return false;
        }

        if (before == 0)
            log.Verbose($"The transient textures' block is {bytes} bytes.");
        else
            log.Verbose($"The transient textures' block went from {before} to {bytes} bytes, after the GPU went idle.");

        _block = block.Value;
        _small = (0, 0);
        _hasLoggedNoMemory = false;

        return true;
    }

    // Allocates a block of bytes of a type in types, at the largest alignment
    // of the placed transients.
    private Result<VulkanMemoryBlock> AllocateBlock(ulong bytes, uint types)
    {
        ulong alignment = 1;
        foreach (Transient transient in _placed)
        {
            alignment = Math.Max(alignment, transient.Requirements.alignment);
        }

        VkMemoryRequirements requirements = new()
        {
            size = bytes,
            alignment = alignment,
            memoryTypeBits = types,
        };

        return allocator.AllocateBlock(requirements, "Transient textures");
    }

    // Waits for the GPU to be idle, then frees the image of each transient of each frame in flight, which keeps its id
    // with no image until its frame places it in the new block.
    private void WaitAndUnplace()
    {
        device.WaitIdle();
        foreach (Transient transient in _named.Values)
        {
            for (int frameInFlight = 0; frameInFlight < transient.Ids.Length; frameInFlight++)
            {
                uint id = transient.Ids[frameInFlight];
                if (transient.Places[frameInFlight] is null || textures[id] is not { } texture)
                    continue;

                textures.FreeImage(texture);
                textures.Replace(id, CreateUnplaced(transient.Description));
                transient.Places[frameInFlight] = null;
            }
        }
    }

    // Logs one time, until a block is made again, that the transient textures get no memory.
    private void LogNoMemory(string reason)
    {
        if (_hasLoggedNoMemory)
            return;

        log.Error($"The transient textures get no memory, so the passes that use them are left out: {reason}");
        _hasLoggedNoMemory = true;
    }

    // Places the frame's image of transient at its offset in the block, unless it is there already,
    // and moves it to no access. False when the texture has no memory this frame.
    // The old image is freed at once: only this frame used it, and its fence has signalled.
    private bool TryBind(Transient transient, int frameInFlight)
    {
        ulong offset = transient.Offset;
        uint id = transient.Ids[frameInFlight];
        if (_block is not { } block || textures[id] is not { } texture)
            return false;

        ref ulong? place = ref transient.Places[frameInFlight];
        if (place == offset)
        {
            Array.Fill(texture.Accesses, GpuAccess.None);
            // The placement left the offset that failed. At that offset the other frame in flight can still fail, so a
            // reset there would log the failure again every second frame.
            if (transient.FailedOffset != offset)
                transient.FailedOffset = null;

            return true;
        }

        // An image is made at its place in the block and stays there, so a new place takes a new image under the same
        // id. A failed one leaves the texture as it was, and the passes that use it are left out.
        Result<VulkanTexture> placed = textures.CreateAliasing(block, offset, transient.Description);
        if (!placed.Ok)
        {
            if (transient.FailedOffset is null)
                log.Error($"The {transient.Description.Name} is not placed: {placed.Error}");

            transient.FailedOffset = offset;

            return false;
        }

        textures.FreeImage(texture);
        textures.Replace(id, placed.Value);
        heap.WriteTexture(id, transient.Description, placed.Value.View, placed.Value.LevelViews);
        place = offset;
        transient.FailedOffset = null;

        return true;
    }

    // Sets what the first use of transient waits for: the last uses of each asked texture that ends
    // before it begins, in memory that it shares.
    private void SetAliasWait(Transient transient, int frameInFlight)
    {
        ulong start = transient.Offset;
        ulong end = start + transient.Requirements.size;
        (VkPipelineStageFlags2 Stages, VkAccessFlags2 Access) wait = (
            VkPipelineStageFlags2.TopOfPipe,
            VkAccessFlags2.None
        );
        foreach (Transient other in _asked)
        {
            ulong otherEnd = other.Offset + other.Requirements.size;
            bool isShared = other.Offset < end && start < otherEnd;
            if (isShared && other.HeldLast < transient.HeldFirst)
                wait = (wait.Stages | other.LastUse.Stages, wait.Access | other.LastUse.Access);
        }

        if (textures[transient.Ids[frameInFlight]] is { } texture)
            texture.AliasWait = wait;
    }

    // Puts the image of each frame in flight in trash, with its id.
    private void Destroy(Transient transient, List<Trash> trash)
    {
        _isPlacementStale = true;
        foreach (uint id in transient.Ids)
        {
            if (id != 0 && textures.Remove(id) is { } removed)
                trash.Add(new(id, removed));
        }
    }

    // One transient texture: its id and place for each frame in flight, its last use in the frame being placed,
    // and its held lifetime.
    private sealed class Transient(TextureDescription description, int number)
    {
        public TextureDescription Description { get; } = description;

        // The order in which the transients were made.
        public int Number { get; } = number;

        public uint[] Ids { get; } = new uint[VulkanFrames.InFlight];

        // The offset in the block of each frame's image, or null when the image is not placed.
        public ulong?[] Places { get; } = new ulong?[VulkanFrames.InFlight];

        public VkMemoryRequirements Requirements { get; set; }

        public ulong Asked { get; set; }

        // The last batch of the frame being placed that uses the texture; -1 when none does.
        public int Last { get; set; }

        // The texture's offset in the block, from the last placement.
        public ulong Offset { get; set; }

        // The first batch of the union of the texture's lifetimes since it was made.
        public int HeldFirst { get; set; } = int.MaxValue;

        // The last batch of the union of the texture's lifetimes since it was made.
        public int HeldLast { get; set; } = -1;

        public (VkPipelineStageFlags2 Stages, VkAccessFlags2 Access) LastUse { get; set; }

        // The offset of the last failure to place the texture, which the log has; null after the texture is placed.
        public ulong? FailedOffset { get; set; }
    }
}
