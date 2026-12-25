using Magic.Graphics.Gpu;
using Xunit;

namespace Magic.Tests.Graphics.Gpu;

/// <summary>
/// The ranges of a pool, as they are allocated and freed.
/// </summary>
/// <remarks>
/// Each allocation follows the one before, and a freed range is used again. Freed ranges that touch join, and a freed
/// range at the end moves the end back.
/// </remarks>
public sealed class RangeAllocatorTests
{
    [Fact]
    public void AnAllocationStartsWhereTheOneBeforeEnds()
    {
        RangeAllocator ranges = new();
        int first = ranges.Allocate(4);

        int second = ranges.Allocate(2);

        Assert.Equal(first + 4, second);
    }

    [Fact]
    public void AFreedRangeIsUsedAgain()
    {
        RangeAllocator ranges = new();
        int first = ranges.Allocate(4);
        ranges.Allocate(4);
        ranges.Free(first, 4);

        int again = ranges.Allocate(4);

        Assert.Equal(first, again);
    }

    [Fact]
    public void ASmallerAllocationLeavesTheRestOfAFreedRange()
    {
        RangeAllocator ranges = new();
        int first = ranges.Allocate(4);
        ranges.Allocate(4);
        ranges.Free(first, 4);
        ranges.Allocate(2);

        int rest = ranges.Allocate(2);

        Assert.Equal(first + 2, rest);
    }

    [Fact]
    public void FreedRangesThatTouchJoin()
    {
        RangeAllocator ranges = new();
        int first = ranges.Allocate(2);
        int second = ranges.Allocate(2);
        ranges.Allocate(2);
        ranges.Free(first, 2);
        ranges.Free(second, 2);

        int both = ranges.Allocate(4);

        Assert.Equal(first, both);
    }

    [Fact]
    public void AFreedRangeAtTheEndMovesTheEndBack()
    {
        RangeAllocator ranges = new();
        ranges.Allocate(4);
        int last = ranges.Allocate(4);

        ranges.Free(last, 4);

        Assert.Equal(last, ranges.End);
    }

    [Fact]
    public void TheUsedCountIsWhatIsAllocatedLessWhatIsFreed()
    {
        RangeAllocator ranges = new();
        int first = ranges.Allocate(4);
        ranges.Allocate(2);

        ranges.Free(first, 4);

        Assert.Equal(2, ranges.UsedCount);
    }

    [Fact]
    public void ANegativeCountIsRefused()
    {
        RangeAllocator ranges = new();

        Assert.Throws<ArgumentOutOfRangeException>(() => ranges.Allocate(-1));
    }
}
