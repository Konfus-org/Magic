using Magic.Graphics.Api;
using Magic.Utils;
using Magic.VulkanGraphics.Heap;

namespace Magic.VulkanGraphics.Frames;

// Keeps the promises of the bytes of readback buffers, and gives each its bytes when the frames that can write its
// buffer are done.
// Call it only on the render thread.
internal sealed unsafe class VulkanReadbacks
{
    private readonly List<Readback> _waiting = [];

    // Promises bytes of buffer for when the frame serial is done. That is the frame that records now, which is the
    // last that can write the buffer.
    public Task<Result<ReadOnlyMemory<byte>>> ReadBackAsync(
        uint id,
        VulkanBuffer buffer,
        long offset,
        int bytes,
        ulong serial
    )
    {
        TaskCompletionSource<Result<ReadOnlyMemory<byte>>> promise = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        if (buffer.Mapped == null || !buffer.Description.Usage.HasFlag(BufferUsages.Readback))
            promise.SetResult(Result.Failure($"buffer {id} is not a readback buffer."));
        else if (offset < 0 || bytes < 0 || offset + bytes > buffer.Description.Bytes)
            promise.SetResult(Result.Failure($"{bytes} bytes at {offset} are outside buffer {id}."));
        else
            _waiting.Add(new Readback(promise, buffer, offset, bytes, serial));

        return promise.Task;
    }

    // Gives its bytes to each promise whose frame is completedSerial or a frame before it.
    public void Complete(ulong completedSerial)
    {
        for (int i = _waiting.Count - 1; i >= 0; i--)
        {
            Readback readback = _waiting[i];
            if (readback.Serial > completedSerial)
                continue;

            byte[] bytes = new byte[readback.Bytes];
            new ReadOnlySpan<byte>(readback.Buffer.Mapped + readback.Offset, readback.Bytes).CopyTo(bytes);
            readback.Promise.TrySetResult(Result.Success<ReadOnlyMemory<byte>>(bytes));
            _waiting.RemoveAt(i);
        }
    }

    // Fails each promise whose frame is serial or a frame after it, for reason:
    // from 0 when the GPU shuts down, or the frame that the GPU refused.
    public void Fail(ulong serial, string reason)
    {
        for (int i = _waiting.Count - 1; i >= 0; i--)
        {
            Readback readback = _waiting[i];
            if (readback.Serial < serial)
                continue;

            readback.Promise.TrySetResult(Result.Failure(reason));
            _waiting.RemoveAt(i);
        }
    }

    // A promise of a buffer's bytes once frame Serial is done.
    private readonly record struct Readback(
        TaskCompletionSource<Result<ReadOnlyMemory<byte>>> Promise,
        VulkanBuffer Buffer,
        long Offset,
        int Bytes,
        ulong Serial
    );
}
