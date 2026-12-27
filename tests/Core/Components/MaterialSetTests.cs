using Magic.Ecs.Components;
using Magic.Media;
using Xunit;

namespace Magic.Tests.Components;

/// <summary>
/// A renderer's material set: equal slots are one set, and the sets made in code that no renderer holds any more are
/// freed.
/// </summary>
public sealed class MaterialSetTests
{
    [Fact]
    public void AnOverrideChangedEveryFrameKeepsTheStoreFlat()
    {
        MaterialSet held = MaterialSet.Of(new MaterialInstance { Handle = new AssetHandle<Material>(7) });
        HashSet<int> renderers = [];
        int settled = 0;
        for (int frame = 0; frame < 100; frame++)
        {
            MaterialInstance slot = held[0];
            slot.Overrides["tint"] = new MaterialParam { X = frame };
            held = held.With(0, slot);
            renderers.Clear();
            renderers.Add(held.Id);
            MaterialSet.Sweep(renderers);
            if (frame == 10)
                settled = MaterialSet.StoredCount;
        }

        Assert.Equal(settled, MaterialSet.StoredCount);
        Assert.Equal(99, held[0].Overrides["tint"].X);
    }

    [Fact]
    public void EqualSlotsAreOneSet()
    {
        MaterialInstance stone = new() { Handle = new AssetHandle<Material>(8) };

        Assert.Equal(MaterialSet.Of(stone).Id, MaterialSet.Empty.With(0, stone).Id);
    }

    [Fact]
    public void OfGivesTheEmptySetForNoSlots()
    {
        MaterialSet set = MaterialSet.Of();

        Assert.Equal(MaterialSet.Empty, set);
    }

    [Fact]
    public void OfLeavesOutTheEmptySlotsAtTheEnd()
    {
        MaterialInstance stone = new() { Handle = new AssetHandle<Material>(20) };

        MaterialSet set = MaterialSet.Of(stone, default, default);

        Assert.Equal(1, set.Count);
    }

    [Fact]
    public void OfKeepsAnEmptySlotBeforeASlotThatIsSet()
    {
        MaterialInstance stone = new() { Handle = new AssetHandle<Material>(21) };

        MaterialSet set = MaterialSet.Of(default, stone);

        Assert.Equal(stone, set[1]);
    }

    [Fact]
    public void OfThrowsForMoreSlotsThanTheCapacity()
    {
        MaterialInstance[] slots = new MaterialInstance[MaterialSet.Capacity + 1];
        Array.Fill(slots, new MaterialInstance { Handle = new AssetHandle<Material>(22) });

        Assert.Throws<ArgumentException>(() => MaterialSet.Of(slots));
    }

    [Fact]
    public void ASlotPastTheEndIsTheEmptySlot()
    {
        MaterialSet set = MaterialSet.Of(new MaterialInstance { Handle = new AssetHandle<Material>(23) });

        MaterialInstance slot = set[5];

        Assert.Equal(default, slot);
    }

    [Fact]
    public void WithSetsOneSlotAndKeepsTheOthers()
    {
        MaterialInstance stone = new() { Handle = new AssetHandle<Material>(24) };
        MaterialInstance wood = new() { Handle = new AssetHandle<Material>(25) };
        MaterialSet set = MaterialSet.Of(stone);

        MaterialSet changed = set.With(1, wood);

        Assert.Equal([stone, wood], changed.All);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(MaterialSet.Capacity)]
    public void WithThrowsForASlotOutsideTheCapacity(int slot)
    {
        MaterialSet set = MaterialSet.Empty;

        Assert.Throws<ArgumentOutOfRangeException>(() => set.With(slot, default));
    }

    [Fact]
    public void SetsWithOtherSlotsAreNotEqual()
    {
        MaterialSet stone = MaterialSet.Of(new MaterialInstance { Handle = new AssetHandle<Material>(26) });

        MaterialSet wood = MaterialSet.Of(new MaterialInstance { Handle = new AssetHandle<Material>(27) });

        Assert.NotEqual(stone, wood);
    }

    [Fact]
    public void ASetMadeInCodeThatNoRendererHoldsIsFreedAfterTwoSweeps()
    {
        MaterialSet set = MaterialSet.Of(new MaterialInstance { Handle = new AssetHandle<Material>(28) });
        MaterialSet.Sweep(new HashSet<int>());

        MaterialSet.Sweep(new HashSet<int>());

        Assert.Equal(0, set.Count);
    }

    [Fact]
    public void ASetMadeInCodeStaysForOneSweepAfterItWasMade()
    {
        MaterialSet set = MaterialSet.Of(new MaterialInstance { Handle = new AssetHandle<Material>(29) });

        MaterialSet.Sweep(new HashSet<int>());

        Assert.Equal(1, set.Count);
    }

    [Fact]
    public void ASetThatARendererHoldsStaysAfterTheSweeps()
    {
        MaterialSet set = MaterialSet.Of(new MaterialInstance { Handle = new AssetHandle<Material>(30) });
        HashSet<int> held = [set.Id];
        MaterialSet.Sweep(held);

        MaterialSet.Sweep(held);

        Assert.Equal(1, set.Count);
    }

    [Fact]
    public void ASetReadFromAFileStaysAfterTheSweeps()
    {
        MaterialSet set = MaterialSet.Read([new MaterialInstance { Handle = new AssetHandle<Material>(31) }]);
        MaterialSet.Sweep(new HashSet<int>());

        MaterialSet.Sweep(new HashSet<int>());

        Assert.Equal(1, set.Count);
    }

    [Fact]
    public void ASetMadeInCodeWithTheSlotsOfASetFromAFileIsThatSet()
    {
        MaterialInstance stone = new() { Handle = new AssetHandle<Material>(32) };
        MaterialSet read = MaterialSet.Read([stone]);

        MaterialSet made = MaterialSet.Of(stone);

        Assert.Equal(read.Id, made.Id);
    }
}
