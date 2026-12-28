using Magic.Graphics.Api;
using Xunit;

namespace Magic.Tests.Graphics.Api;

/// <summary>
/// The size of a buffer that grows with what it holds, in few steps so that it is seldom made again.
/// </summary>
public sealed class BufferDescriptionTests
{
    private const long Megabyte = 1 << 20;

    [Theory]
    [InlineData(1000, 1024)]
    [InlineData(1024, 1024)]
    [InlineData((5 * Megabyte) + 1, 8 * Megabyte)]
    public void ASmallBufferGrowsToAPowerOfTwo(long bytes, long size)
    {
        BufferDescription description = BufferDescription.CreateGrowing(new ResourceHandle<GpuBuffer>("Rows"), bytes);

        Assert.Equal(size, description.Bytes);
    }

    [Theory]
    [InlineData((8 * Megabyte) + 1, 10 * Megabyte)]
    [InlineData(33 * Megabyte, 40 * Megabyte)]
    [InlineData(40 * Megabyte, 40 * Megabyte)]
    public void ALargeBufferGrowsByAnEighthOfThePowerOfTwo(long bytes, long size)
    {
        BufferDescription description = BufferDescription.CreateGrowing(new ResourceHandle<GpuBuffer>("Rows"), bytes);

        Assert.Equal(size, description.Bytes);
    }

    [Fact]
    public void ABufferIsNotSmallerThanItsLeastSize()
    {
        BufferDescription description = BufferDescription.CreateGrowing(
            new ResourceHandle<GpuBuffer>("Rows"),
            bytes: 0,
            minBytes: 4096
        );

        Assert.Equal(4096, description.Bytes);
    }
}
