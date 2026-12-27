using Magic.VulkanGraphics.Heap;
using Xunit;

namespace Magic.VulkanGraphics.Tests.Heap;

/// <summary>
/// The slots of the heap: each holds an item under an id that the shaders use, and slot 0 is for none.
/// </summary>
public sealed class SlotsTests
{
    [Fact]
    public void TheFirstIdIsNotTheIdOfNone()
    {
        Names slots = new(capacity: 4);

        slots.TryAdd("First", out uint id);

        Assert.Equal((1u, "First"), (id, slots[id]));
    }

    [Fact]
    public void AFullHeapTakesNoItem()
    {
        Names slots = new(capacity: 2);
        slots.TryAdd("First", out _);

        bool isAdded = slots.TryAdd("Second", out _);

        Assert.False(isAdded);
    }

    [Fact]
    public void ARemovedItemIsGone()
    {
        Names slots = new(capacity: 4);
        slots.TryAdd("First", out uint id);

        string? removed = slots.Remove(id);

        Assert.Equal(("First", null), (removed, slots[id]));
    }

    [Fact]
    public void TheSlotOfARemovedItemWaitsForItsRelease()
    {
        Names slots = new(capacity: 4);
        slots.TryAdd("First", out uint first);
        slots.Remove(first);

        slots.TryAdd("Second", out uint second);

        Assert.NotEqual(first, second);
    }

    [Fact]
    public void AReleasedSlotIsUsedAgain()
    {
        Names slots = new(capacity: 2);
        slots.TryAdd("First", out uint first);
        slots.Remove(first);
        slots.Free(first);

        slots.TryAdd("Second", out uint second);

        Assert.Equal((first, "Second"), (second, slots[first]));
    }

    [Fact]
    public void AnIdPastTheLastSlotHoldsNothing()
    {
        Names slots = new(capacity: 4);

        string? item = slots[3];

        Assert.Null(item);
    }

    // Slots that give a slot free, as the heap does when the GPU no longer uses it.
    private sealed class Names(uint capacity) : Slots<string>(capacity)
    {
        public void Free(uint id) => Release(id);
    }
}
