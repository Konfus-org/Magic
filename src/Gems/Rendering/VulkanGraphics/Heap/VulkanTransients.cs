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
/// The placement is the one of Ipotrick's "Practical, efficient render graphs": the longest lifetimes first, each at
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
    VulkanHeap heap
) : Disposable
{
    /// <summary>
    /// The frames in a row that a transient texture can go unasked for before it is destroyed.
    /// </summary>
    private const int UnusedFrames = 3;

    /// <summary>
    /// The bytes that a block's size is rounded up to: 1 MiB.
    /// </summary>
    private const ulong BlockGranularity = 1 << 20;

    /// <summary>
    /// The frames in a row whose need stays at or below three quarters of the block before the block shrinks to the
    /// largest need of those frames.
    /// </summary>
    private const int ShrinkFrames = 300;

    private readonly Dictionary<int, Transient> _named = [];

    /// <summary>
    /// The transient asked for under each heap id of the current frame.
    /// </summary>
    private readonly Dictionary<uint, Transient> _byId = [];

    /// <summary>
    /// The transients that the current frame asked for.
    /// </summary>
    private readonly List<Transient> _asked = [];

    /// <summary>
    /// Each transient that lives, in the order of the placement.
    /// </summary>
    private readonly List<Transient> _placed = [];

    /// <summary>
    /// The ids of the asked transients that have no memory this frame.
    /// </summary>
    private readonly HashSet<uint> _missing = [];

    private VulkanMemoryBlock? _block;

    /// <summary>
    /// The frames in a row whose need stayed at or below three quarters of the block, and the largest need of them.
    /// </summary>
    private (int Frames, ulong Bytes) _small;

    private bool _hasLoggedNoMemory;

    /// <summary>
    /// Whether a transient was made or destroyed, or a held lifetime grew, since the last placement.
    /// </summary>
    private bool _isPlacementStale;

    /// <summary>
    /// The bytes that the last placement needs, and the memory types that suit each of its transients.
    /// </summary>
    private (ulong Bytes, uint Types) _placement;

    /// <summary>
    /// The number of the next transient that is made: it breaks the ties of the placement's order, so the order is the
    /// same in each frame.
    /// </summary>
    private int _nextNumber;

    /// <summary>
    /// Gets the transient texture of the description's resource for frame <paramref name="frame"/>.
    /// </summary>
    /// <remarks>
    /// The same resource gives the same id in each frame that runs as the same frame in flight. A changed description
    /// makes the texture again, and puts the old one in <paramref name="trash"/>. A frame that asks for one resource
    /// with two descriptions has two textures for one resource, so the second ask fails.
    /// </remarks>
    public Result<GpuTexture> Get(in TextureDescription description, int frame, ulong serial, List<Trash> trash)
    {
        if (_named.TryGetValue(description.Id.Id, out Transient? transient) && transient.Description != description)
        {
            if (transient.Asked == serial)
                return Result.Failure(
                    $"the frame asks for two transient textures named {description.Name}: give each its own name"
                );

            Destroy(transient, trash);
            _named.Remove(description.Id.Id);
            transient = null;
        }

        if (transient is null)
        {
            transient = new Transient(description, _nextNumber++);
            _named[description.Id.Id] = transient;
            _isPlacementStale = true;
        }

        transient.Asked = serial;
        if (transient.Ids[frame] == 0)
        {
            Result<uint> added = Add(transient);
            if (!added.Ok)
                return Result.Failure($"the {description.Name} was not made: {added.Error}");

            transient.Ids[frame] = added.Value;
        }

        uint id = transient.Ids[frame];
        if (_byId.TryAdd(id, transient))
            _asked.Add(transient);

        return Result.Success(new GpuTexture(id));
    }

    /// <summary>
    /// Places each transient texture of frame <paramref name="frame"/> in the block, from its lifetime in the passes of
    /// <paramref name="commands"/> that <paramref name="recordings"/> record, and readies it for its first use. False
    /// when the frame has none.
    /// </summary>
    /// <remarks>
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
    public bool Place(in GpuCommands commands, int frame, Span<Recording> recordings)
    {
        if (_asked.Count == 0)
            return false;

        FindLifetimes(commands, recordings);
        if (_isPlacementStale)
            PlaceAll();

        (ulong bytes, uint types) = _placement;
        _missing.Clear();
        bool hasBlock = HasBlockFor(bytes, types)
            ? ShrinkIfLarge(bytes, types)
            : TryGrowBlock(AlignUp(bytes, BlockGranularity), types);
        if (hasBlock)
        {
            foreach (Transient transient in _asked)
            {
                if (Bind(transient, frame))
                    SetAliasWait(transient, frame);
                else
                    _missing.Add(transient.Ids[frame]);
            }
        }
        else
        {
            foreach (Transient transient in _asked)
            {
                _missing.Add(transient.Ids[frame]);
            }
        }

        if (_missing.Count > 0)
            LeaveOutMissing(commands, recordings);

        // The next frame asks again.
        _asked.Clear();
        _byId.Clear();

        return true;
    }

    /// <summary>
    /// Destroys each transient texture that no frame asked for in the last <see cref="UnusedFrames"/> frames before
    /// frame <paramref name="serial"/>.
    /// </summary>
    public void DestroyUnasked(ulong serial, List<Trash> trash)
    {
        foreach ((int id, Transient transient) in _named)
        {
            if (serial - transient.Asked < UnusedFrames)
                continue;

            Destroy(transient, trash);
            _named.Remove(id);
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

    private static bool IsOverlapping(Transient a, Transient b) =>
        a.HeldFirst <= b.HeldLast && b.HeldFirst <= a.HeldLast;

    private static int ComparePlacement(Transient a, Transient b)
    {
        if (a.HeldLast - a.HeldFirst != b.HeldLast - b.HeldFirst)
            return (b.HeldLast - b.HeldFirst).CompareTo(a.HeldLast - a.HeldFirst);

        if (a.Requirements.size != b.Requirements.size)
            return b.Requirements.size.CompareTo(a.Requirements.size);

        return a.Number.CompareTo(b.Number);
    }

    private static ulong AlignUp(ulong value, ulong alignment) => (value + alignment - 1) / alignment * alignment;

    /// <summary>
    /// A texture with no image: a transient's before its frame places it.
    /// </summary>
    private static VulkanTexture CreateUnplaced(in TextureDescription description) =>
        new()
        {
            Image = VkImage.Null,
            Allocation = null,
            Description = description,
            LevelViews = [],
            Accesses = new GpuAccess[description.Levels],
        };

    /// <summary>
    /// Takes an id of the heap for <paramref name="transient"/>, with no image until it is placed, and reads the memory
    /// that its image needs.
    /// </summary>
    /// <remarks>
    /// The heap's descriptor of the id is written when the image is placed. Until then no recorded pass uses it, as a
    /// pass that uses a texture with no memory is left out.
    /// </remarks>
    private Result<uint> Add(Transient transient)
    {
        if (!textures.TryAdd(CreateUnplaced(transient.Description), out uint id))
            return Result.Failure($"the heap holds its {VulkanHeap.Textures} textures already.");

        transient.Requirements = textures.GetImageRequirements(transient.Description);

        return Result.Success(id);
    }

    /// <summary>
    /// Sets the first and last batch that use each asked texture, the stages and access of its last batch, and grows
    /// its held lifetime to hold them.
    /// </summary>
    /// <remarks>
    /// A texture that no pass uses lives in the first batch alone.
    /// </remarks>
    private void FindLifetimes(in GpuCommands commands, ReadOnlySpan<Recording> recordings)
    {
        foreach (Transient transient in _asked)
        {
            transient.First = int.MaxValue;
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

                foreach (GpuUse use in passes[i].Uses.Span)
                {
                    if (isClearOnly && use.Access is not (GpuAccess.ColorTarget or GpuAccess.DepthTarget))
                        continue;

                    if (!use.IsTexture || !_byId.TryGetValue(use.Id, out Transient? transient))
                        continue;

                    (VkPipelineStageFlags2 stages, VkAccessFlags2 access) = use.Access.ToStageAndAccess();
                    if (batch > transient.Last)
                        transient.LastUse = (VkPipelineStageFlags2.None, VkAccessFlags2.None);

                    transient.LastUse = (transient.LastUse.Stages | stages, transient.LastUse.Access | access);
                    transient.First = Math.Min(transient.First, batch);
                    transient.Last = batch;
                }
            }
        }

        foreach (Transient transient in _asked)
        {
            if (transient.Last < 0)
            {
                transient.First = 0;
                transient.Last = 0;
            }

            if (transient.First >= transient.HeldFirst && transient.Last <= transient.HeldLast)
                continue;

            transient.HeldFirst = Math.Min(transient.HeldFirst, transient.First);
            transient.HeldLast = Math.Max(transient.HeldLast, transient.Last);
            _isPlacementStale = true;
        }
    }

    /// <summary>
    /// Places each transient that lives in the block, by its held lifetime, and keeps what the placement needs.
    /// </summary>
    private void PlaceAll()
    {
        // The longest lifetime first, then the biggest: the sand fills the glass around the stones. The number of each
        // transient breaks a tie, so equal transients keep their order.
        _placed.Clear();
        _placed.AddRange(_named.Values);
        _placed.Sort(ComparePlacement);
        _placement = (0, uint.MaxValue);
        for (int i = 0; i < _placed.Count; i++)
        {
            Transient transient = _placed[i];
            transient.Offset = FindOffset(i);
            _placement = (
                Math.Max(_placement.Bytes, transient.Offset + transient.Requirements.size),
                _placement.Types & transient.Requirements.memoryTypeBits
            );
        }

        _isPlacementStale = false;
    }

    /// <summary>
    /// The lowest offset, at the texture's alignment, where texture <paramref name="index"/> of the placement overlaps
    /// no texture placed before it whose lifetime overlaps its own.
    /// </summary>
    private ulong FindOffset(int index)
    {
        Transient transient = _placed[index];
        ulong alignment = Math.Max(1, transient.Requirements.alignment);
        ulong size = transient.Requirements.size;

        // Each candidate is the start of the block or the end of a placed texture; the lowest that fits wins.
        ulong best = ulong.MaxValue;
        for (int candidate = -1; candidate < index; candidate++)
        {
            ulong offset =
                candidate < 0
                    ? 0
                    : AlignUp(_placed[candidate].Offset + _placed[candidate].Requirements.size, alignment);
            if (offset < best && Fits(index, offset, size))
                best = offset;
        }

        return best;
    }

    private bool Fits(int index, ulong offset, ulong size)
    {
        for (int placed = 0; placed < index; placed++)
        {
            ulong start = _placed[placed].Offset;
            ulong end = start + _placed[placed].Requirements.size;
            if (IsOverlapping(_placed[placed], _placed[index]) && offset < end && start < offset + size)
                return false;
        }

        return true;
    }

    /// <summary>
    /// Leaves out of the recording each pass that uses a texture with no memory.
    /// </summary>
    private void LeaveOutMissing(in GpuCommands commands, Span<Recording> recordings)
    {
        ReadOnlySpan<GpuPass> passes = commands.Passes.Span;
        for (int i = 0; i < passes.Length; i++)
        {
            foreach (GpuUse use in passes[i].Uses.Span)
            {
                if (use.IsTexture && _missing.Contains(use.Id))
                {
                    recordings[i] = Recording.LeftOut;

                    break;
                }
            }
        }
    }

    /// <summary>
    /// Whether the block holds <paramref name="bytes"/> in a type of <paramref name="types"/>.
    /// </summary>
    private bool HasBlockFor(ulong bytes, uint types) =>
        _block is not null && _block.Bytes >= bytes && (types & (1u << (int)_block.MemoryType)) != 0;

    /// <summary>
    /// Counts the frames in a row that need three quarters of the block or less, and after
    /// <see cref="ShrinkFrames"/> of them makes the block again at the largest need of those frames. True: the block,
    /// smaller or not, holds the frame.
    /// </summary>
    private bool ShrinkIfLarge(ulong bytes, uint types)
    {
        if (_block is null || bytes > _block.Bytes / 4 * 3)
        {
            _small = (0, 0);

            return true;
        }

        _small = (_small.Frames + 1, Math.Max(_small.Bytes, bytes));
        if (_small.Frames < ShrinkFrames)
            return true;

        ulong smaller = AlignUp(_small.Bytes, BlockGranularity);
        _small = (0, 0);
        if (smaller >= _block.Bytes)
            return true;

        // The smaller block is made first, so that the block before, which holds the frame, stays when it fails.
        Result<VulkanMemoryBlock> block = AllocateBlock(smaller, types);
        if (!block.Ok)
        {
            Log.Verbose($"The transient textures' block stays at {_block.Bytes} bytes: {block.Error}");

            return true;
        }

        // The smaller block goes in place of the block before, which is freed when the GPU is idle.
        ulong before = _block.Bytes;
        WaitAndUnplace();
        allocator.FreeBlock(_block);
        _block = block.Value;
        Log.Verbose($"The transient textures' block went from {before} to {_block.Bytes} bytes.");

        return true;
    }

    /// <summary>
    /// Makes a block of <paramref name="bytes"/> of a type in <paramref name="types"/>, in place of the block before,
    /// which cannot hold the frame. False when it gets no memory.
    /// </summary>
    /// <remarks>
    /// The block before is freed first, so that the new one alone has to fit. A frame needs a bigger block while the
    /// world loads, when the view's size changes, and when a frame needs more than the block that a shrink left.
    /// </remarks>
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
            Log.Verbose($"The transient textures' block is {bytes} bytes.");
        else
            Log.Verbose($"The transient textures' block went from {before} to {bytes} bytes, after the GPU went idle.");

        _block = block.Value;
        _small = (0, 0);
        _hasLoggedNoMemory = false;

        return true;
    }

    /// <summary>
    /// Allocates a block of <paramref name="bytes"/> of a type in <paramref name="types"/>, at the largest alignment
    /// of the placed transients.
    /// </summary>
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

    /// <summary>
    /// Waits for the GPU to be idle, then frees the image of each transient of each frame in flight, which keeps its id
    /// with no image until its frame places it in the new block.
    /// </summary>
    private void WaitAndUnplace()
    {
        device.WaitIdle();
        foreach (Transient transient in _named.Values)
        {
            for (int frame = 0; frame < transient.Ids.Length; frame++)
            {
                uint id = transient.Ids[frame];
                if (transient.Places[frame] is null || textures[id] is not { } texture)
                    continue;

                textures.FreeImage(texture);
                textures.Replace(id, CreateUnplaced(transient.Description));
                transient.Places[frame] = null;
            }
        }
    }

    /// <summary>
    /// Logs one time, until a block is made again, that the transient textures get no memory.
    /// </summary>
    private void LogNoMemory(string reason)
    {
        if (_hasLoggedNoMemory)
            return;

        Log.Error($"The transient textures get no memory, so the passes that use them are left out: {reason}");
        _hasLoggedNoMemory = true;
    }

    /// <summary>
    /// Places the frame's image of <paramref name="transient"/> at its offset in the block, unless it is there already,
    /// and moves it to no access. False when the texture has no memory this frame.
    /// </summary>
    /// <remarks>
    /// The old image is freed at once: only this frame used it, and its fence has signalled.
    /// </remarks>
    private bool Bind(Transient transient, int frame)
    {
        ulong offset = transient.Offset;
        uint id = transient.Ids[frame];
        if (_block is not { } block || textures[id] is not { } texture)
            return false;

        ref ulong? place = ref transient.Places[frame];
        if (place == offset)
        {
            Array.Fill(texture.Accesses, GpuAccess.None);

            return true;
        }

        // An image is made at its place in the block and stays there, so a new place takes a new image under the same
        // id. A failed one leaves the texture as it was, and the passes that use it are left out.
        Result<VulkanTexture> placed = textures.CreateAliasing(block, offset, transient.Description);
        if (!placed.Ok)
        {
            Log.Error($"The {transient.Description.Name} is not placed: {placed.Error}");

            return false;
        }

        textures.FreeImage(texture);
        textures.Replace(id, placed.Value);
        heap.WriteTexture(id, transient.Description, placed.Value.View, placed.Value.LevelViews);
        place = offset;

        return true;
    }

    /// <summary>
    /// Sets what the first use of <paramref name="transient"/> waits for: the last uses of each asked texture that ends
    /// before it begins, in memory that it shares.
    /// </summary>
    private void SetAliasWait(Transient transient, int frame)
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

        if (textures[transient.Ids[frame]] is { } texture)
            texture.AliasWait = wait;
    }

    /// <summary>
    /// Puts the image of each frame in flight in <paramref name="trash"/>, with its id.
    /// </summary>
    private void Destroy(Transient transient, List<Trash> trash)
    {
        _isPlacementStale = true;
        foreach (uint id in transient.Ids)
        {
            if (id != 0 && textures.Remove(id) is { } removed)
                trash.Add(new(id, removed));
        }
    }

    /// <summary>
    /// One transient texture: its id and place for each frame in flight, its lifetime in the frame being placed, and
    /// its held lifetime.
    /// </summary>
    private sealed class Transient(TextureDescription description, int number)
    {
        public TextureDescription Description { get; } = description;

        /// <summary>
        /// The order in which the transients were made.
        /// </summary>
        public int Number { get; } = number;

        public uint[] Ids { get; } = new uint[VulkanFrames.InFlight];

        /// <summary>
        /// The offset in the block of each frame's image, or null when the image is not placed.
        /// </summary>
        public ulong?[] Places { get; } = new ulong?[VulkanFrames.InFlight];

        public VkMemoryRequirements Requirements { get; set; }

        public ulong Asked { get; set; }

        public int First { get; set; }

        public int Last { get; set; }

        /// <summary>
        /// The texture's offset in the block, from the last placement.
        /// </summary>
        public ulong Offset { get; set; }

        /// <summary>
        /// The first batch of the union of the texture's lifetimes since it was made.
        /// </summary>
        public int HeldFirst { get; set; } = int.MaxValue;

        /// <summary>
        /// The last batch of the union of the texture's lifetimes since it was made.
        /// </summary>
        public int HeldLast { get; set; } = -1;

        public (VkPipelineStageFlags2 Stages, VkAccessFlags2 Access) LastUse { get; set; }
    }
}
