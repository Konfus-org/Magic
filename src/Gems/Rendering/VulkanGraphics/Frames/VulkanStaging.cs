using System.Diagnostics;
using Magic.Graphics.Api;
using Magic.Utils;
using Magic.VulkanGraphics.Heap;

namespace Magic.VulkanGraphics.Frames;

/// <summary>
/// Holds the staging ring of one frame in flight: the memory that the CPU fills and the frame's copies read.
/// </summary>
/// <remarks>
/// The ring grows when its frame needs more. It shrinks back after the frame needed no more than <see cref="Bytes"/>
/// for a while. Call it only on the render thread.
/// </remarks>
internal sealed unsafe class VulkanStaging
{
    // A staging ring's size while frames upload only what a normal frame does.
    private const long Bytes = 8L * 1024 * 1024;

    // A grown staging ring stays this long, so a load that uploads every few frames does not grow it each time.
    private const double KeptSec = 2;

    private readonly VulkanBuffers _buffers;

    private readonly int _alignment;

    private readonly int _frame;

    private Ring _ring;

    // When the frame last needed more than Bytes, in Stopwatch ticks.
    private long _neededTimestamp;

    /// <summary>
    /// Makes the ring of the frame in flight of index <paramref name="frame"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">If the ring gets no memory.</exception>
    public VulkanStaging(VulkanBuffers buffers, int alignment, int frame)
    {
        _buffers = buffers;
        _alignment = alignment;
        _frame = frame;
        Result<Ring> ring = CreateRing(Bytes);
        if (!ring.Ok)
            throw new InvalidOperationException($"Frame {frame} has no staging ring: {ring.Error}");

        _ring = ring.Value;
    }

    /// <summary>
    /// Empties the ring for the uploads of the next frame. Call it only after the GPU is done with what the frame
    /// last held.
    /// </summary>
    public void Begin()
    {
        _ring.Offset = 0;
        bool isGrown = _ring.Buffer.Description.Bytes > Bytes;
        if (!isGrown || Stopwatch.GetElapsedTime(_neededTimestamp).TotalSeconds <= KeptSec)
            return;

        // The GPU is done with the ring, so a grown one that the frame has not needed for a while is freed at once.
        // When the smaller ring is not made, the frame keeps the grown one.
        Result<Ring> smaller = CreateRing(Bytes);
        if (!smaller.Ok)
            return;

        _buffers.Free(_ring.Id, _ring.Buffer);
        _ring = smaller.Value;
    }

    /// <summary>
    /// Gets room for <paramref name="bytes"/> in the ring, and grows the ring when the frame needs more.
    /// </summary>
    /// <remarks>
    /// The ring that a grown one replaces goes into <paramref name="trash"/>. It returns <c>default</c> when the ring
    /// cannot grow, and the render graph tells that failure.
    /// </remarks>
    public GpuUpload Upload(int bytes, List<Trash> trash)
    {
        long offset = (_ring.Offset + _alignment - 1) / _alignment * _alignment;
        if (offset + bytes > Bytes)
            _neededTimestamp = Stopwatch.GetTimestamp();

        if (offset + bytes > _ring.Buffer.Description.Bytes)
        {
            Result<Ring> grown = CreateRing(Math.Max(_ring.Buffer.Description.Bytes * 2, offset + bytes));
            if (!grown.Ok)
                return default;

            // The old ring stays in the heap until the frame has run: the copies recorded so far name it by its id
            // when the frame's commands are translated at submit.
            trash.Add(new Trash(_ring.Id, _ring.Buffer));
            _ring = grown.Value;
            offset = 0;
        }

        _ring.Offset = offset + bytes;

        return new GpuUpload(
            new GpuBuffer(_ring.Id),
            (ulong)offset,
            new Span<byte>(_ring.Buffer.Mapped + offset, bytes)
        );
    }

    // A new ring of the frame in the heap. The caller frees the ring before, if any.
    private Result<Ring> CreateRing(long bytes)
    {
        Result<GpuBuffer> made = _buffers.Create(
            new BufferDescription(new ResourceHandle<GpuBuffer>($"Staging {_frame}"), bytes, BufferUsages.Upload)
        );
        if (!made.Ok)
            return Result.Failure($"the staging ring of {bytes} bytes was not made: {made.Error}");

        uint id = made.Value.Id;
        VulkanBuffer buffer = _buffers[id] ?? throw new InvalidOperationException("The staging ring left the heap.");

        return Result.Success(new Ring(id, buffer));
    }

    /// <summary>
    /// A ring: its buffer, the buffer's id, and where the next upload starts.
    /// </summary>
    private sealed class Ring(uint id, VulkanBuffer buffer)
    {
        public uint Id { get; } = id;

        public VulkanBuffer Buffer { get; } = buffer;

        public long Offset { get; set; }
    }
}
