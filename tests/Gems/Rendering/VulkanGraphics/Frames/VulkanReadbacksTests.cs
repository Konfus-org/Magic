using System.Runtime.CompilerServices;
using Magic.Graphics.Api;
using Magic.Utils;
using Magic.VulkanGraphics.Frames;
using Magic.VulkanGraphics.Heap;
using Xunit;

namespace Magic.VulkanGraphics.Tests.Frames;

/// <summary>
/// The reads of the buffers of the GPU, which end when the frame that writes the buffer is done.
/// </summary>
public sealed class VulkanReadbacksTests
{
    [Fact]
    public async Task AReadGivesTheBytesOfItsRangeWhenItsFrameIsDone()
    {
        VulkanReadbacks readbacks = new();
        VulkanBuffer buffer = CreateBuffer([1, 2, 3, 4]);
        Task<Result<ReadOnlyMemory<byte>>> read = readbacks.ReadBackAsync(1, buffer, offset: 1, bytes: 2, serial: 5);

        readbacks.Complete(completedSerial: 5);

        Result<ReadOnlyMemory<byte>> result = await read.ConfigureAwait(true);
        Assert.Equal([2, 3], result.Value.ToArray());
    }

    [Fact]
    public void AReadWaitsWhileItsFrameIsNotDone()
    {
        VulkanReadbacks readbacks = new();
        Task<Result<ReadOnlyMemory<byte>>> read = readbacks.ReadBackAsync(1, CreateBuffer([1]), 0, 1, serial: 5);

        readbacks.Complete(completedSerial: 4);

        Assert.False(read.IsCompleted);
    }

    [Fact]
    public async Task ABufferThatIsNotForReadsFails()
    {
        VulkanReadbacks readbacks = new();
        VulkanBuffer buffer = CreateBuffer([1], BufferUsages.Storage);

        Result<ReadOnlyMemory<byte>> read = await readbacks.ReadBackAsync(7, buffer, 0, 1, serial: 5);

        Assert.Equal("buffer 7 is not a readback buffer.", read.Error);
    }

    [Theory]
    [InlineData(-1, 1)]
    [InlineData(0, -1)]
    [InlineData(3, 2)]
    public async Task ARangeOutsideTheBufferFails(long offset, int bytes)
    {
        VulkanReadbacks readbacks = new();
        VulkanBuffer buffer = CreateBuffer([1, 2, 3, 4]);

        Result<ReadOnlyMemory<byte>> read = await readbacks.ReadBackAsync(7, buffer, offset, bytes, serial: 5);

        Assert.Equal($"{bytes} bytes at {offset} are outside buffer 7.", read.Error);
    }

    [Fact]
    public async Task ALostFrameFailsItsReads()
    {
        VulkanReadbacks readbacks = new();
        Task<Result<ReadOnlyMemory<byte>>> read = readbacks.ReadBackAsync(1, CreateBuffer([1]), 0, 1, serial: 5);

        readbacks.Fail(serial: 5, "the device was lost.");

        Result<ReadOnlyMemory<byte>> result = await read.ConfigureAwait(true);
        Assert.Equal("the device was lost.", result.Error);
    }

    [Fact]
    public void ALostFrameLeavesTheReadsOfTheFramesBefore()
    {
        VulkanReadbacks readbacks = new();
        Task<Result<ReadOnlyMemory<byte>>> read = readbacks.ReadBackAsync(1, CreateBuffer([1]), 0, 1, serial: 5);

        readbacks.Fail(serial: 6, "the device was lost.");

        Assert.False(read.IsCompleted);
    }

    // A buffer over pinned memory, with no buffer of Vulkan behind it.
    private static unsafe VulkanBuffer CreateBuffer(
        ReadOnlySpan<byte> content,
        BufferUsages usage = BufferUsages.Readback
    )
    {
        byte[] memory = GC.AllocateArray<byte>(content.Length, pinned: true);
        content.CopyTo(memory);

        return new VulkanBuffer
        {
            Buffer = default,
            Allocation = null,
            Description = new BufferDescription(new ResourceHandle<GpuBuffer>("Read"), content.Length, usage),
            Mapped = (byte*)Unsafe.AsPointer(ref memory[0]),
        };
    }
}
