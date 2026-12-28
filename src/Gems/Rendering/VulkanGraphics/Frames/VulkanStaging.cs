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

    private readonly int _frameInFlight;

    private readonly TimeProvider _time;

    private (uint Id, VulkanBuffer Buffer) _ring;

    // Where in the ring the next upload starts.
    private long _offset;

    // When the frame last needed more than Bytes, as a timestamp of _time.
    private long _neededTimestamp;

    /// <summary>
    /// Makes the ring of the frame in flight of index <paramref name="frameInFlight"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">If the ring gets no memory.</exception>
    public VulkanStaging(VulkanBuffers buffers, int alignment, int frameInFlight, TimeProvider time)
    {
        _buffers = buffers;
        _alignment = alignment;
        _frameInFlight = frameInFlight;
        _time = time;
        Result<(uint Id, VulkanBuffer Buffer)> ring = CreateRing(Bytes);
        if (!ring.Ok)
            throw new InvalidOperationException($"Frame {frameInFlight} has no staging ring: {ring.Error}");

        _ring = ring.Value;
    }

    /// <summary>
    /// Empties the ring for the uploads of the next frame.
    /// </summary>
    /// <remarks>
    /// Call it only after the GPU is done with what the frame last held.
    /// </remarks>
    public void Begin()
    {
        _offset = 0;
        bool isGrown = _ring.Buffer.Description.Bytes > Bytes;
        if (!isGrown || _time.GetElapsedTime(_neededTimestamp).TotalSeconds <= KeptSec)
            return;

        // The GPU is done with the ring, so a grown one that the frame has not needed for a while is freed at once.
        // When the smaller ring is not made, the frame keeps the grown one.
        Result<(uint Id, VulkanBuffer Buffer)> smaller = CreateRing(Bytes);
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
        long offset = (_offset + _alignment - 1) / _alignment * _alignment;
        if (offset + bytes > Bytes)
            _neededTimestamp = _time.GetTimestamp();

        if (offset + bytes > _ring.Buffer.Description.Bytes)
        {
            Result<(uint Id, VulkanBuffer Buffer)> grown = CreateRing(
                Math.Max(_ring.Buffer.Description.Bytes * 2, offset + bytes)
            );
            if (!grown.Ok)
                return default;

            // The old ring stays in the heap until the frame has run: the copies recorded so far name it by its id
            // when the frame's commands are translated at submit.
            trash.Add(new Trash(_ring.Id, _ring.Buffer));
            _ring = grown.Value;
            offset = 0;
        }

        _offset = offset + bytes;

        return new GpuUpload(
            new GpuBuffer(_ring.Id),
            (ulong)offset,
            new Span<byte>(_ring.Buffer.Mapped + offset, bytes)
        );
    }

    // A new ring of the frame in the heap. The caller frees the ring before, if any.
    private Result<(uint Id, VulkanBuffer Buffer)> CreateRing(long bytes)
    {
        Result<GpuBuffer> created = _buffers.Create(
            new BufferDescription(
                new ResourceHandle<GpuBuffer>($"Staging {_frameInFlight}"),
                bytes,
                BufferUsages.Upload
            )
        );
        if (!created.Ok)
            return Result.Failure($"the staging ring of {bytes} bytes was not made: {created.Error}");

        uint id = created.Value.Id;
        VulkanBuffer buffer = _buffers[id] ?? throw new InvalidOperationException("The staging ring left the heap.");

        return Result.Success((id, buffer));
    }
}
