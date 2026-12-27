using Magic.Ecs.Components;
using Magic.Media;
using Magic.Testing;
using Magic.Worlds;
using Xunit;

namespace Magic.Tests.Ecs.Components;

/// <summary>
/// The material sets of a run: equal slots are one set, and the sets made in code that no renderer holds any more are
/// freed.
/// </summary>
public sealed class MaterialSetsTests
{
    [Fact]
    public void AnOverrideChangedEveryFrameKeepsTheStoreFlat()
    {
        MaterialSets sets = new();
        MaterialSet held = sets.Add(new MaterialInstance { Handle = new AssetHandle<Material>(7) });
        held = ChangeTintEachFrame(sets, held, 0, 11);
        int settled = sets.Count;

        ChangeTintEachFrame(sets, held, 11, 100);

        Assert.Equal(settled, sets.Count);
    }

    [Fact]
    public void AnOverrideChangedEveryFrameHasTheValueOfTheLastFrame()
    {
        MaterialSets sets = new();
        MaterialSet held = sets.Add(new MaterialInstance { Handle = new AssetHandle<Material>(33) });

        held = ChangeTintEachFrame(sets, held, 0, 100);

        Assert.Equal(99, sets.GetSlot(held, 0).Overrides["tint"].X);
    }

    [Fact]
    public void EqualSlotsAreOneSet()
    {
        MaterialSets sets = new();
        MaterialInstance stone = new() { Handle = new AssetHandle<Material>(8) };
        MaterialSet first = sets.Add(stone);

        MaterialSet second = sets.With(MaterialSet.None, 0, stone);

        Assert.Equal(first.Id, second.Id);
    }

    [Fact]
    public void AddGivesTheEmptySetForNoSlots()
    {
        MaterialSets sets = new();

        MaterialSet set = sets.Add();

        Assert.Equal(MaterialSet.None, set);
    }

    [Fact]
    public void AddLeavesOutTheEmptySlotsAtTheEnd()
    {
        MaterialSets sets = new();
        MaterialInstance stone = new() { Handle = new AssetHandle<Material>(20) };

        MaterialSet set = sets.Add(stone, default, default);

        Assert.Single(sets.Get(set));
    }

    [Fact]
    public void AddKeepsAnEmptySlotBeforeASlotThatIsSet()
    {
        MaterialSets sets = new();
        MaterialInstance stone = new() { Handle = new AssetHandle<Material>(21) };

        MaterialSet set = sets.Add(default, stone);

        Assert.Equal(stone, sets.GetSlot(set, 1));
    }

    [Fact]
    public void AddThrowsForMoreSlotsThanTheCapacity()
    {
        MaterialSets sets = new();
        MaterialInstance[] slots = new MaterialInstance[MaterialSet.Capacity + 1];
        Array.Fill(slots, new MaterialInstance { Handle = new AssetHandle<Material>(22) });

        Assert.Throws<ArgumentException>(() => sets.Add(slots));
    }

    [Fact]
    public void ASlotPastTheEndIsTheEmptySlot()
    {
        MaterialSets sets = new();
        MaterialSet set = sets.Add(new MaterialInstance { Handle = new AssetHandle<Material>(23) });

        MaterialInstance slot = sets.GetSlot(set, 5);

        Assert.Equal(default, slot);
    }

    [Fact]
    public void WithSetsTheSlot()
    {
        MaterialSets sets = new();
        MaterialInstance stone = new() { Handle = new AssetHandle<Material>(24) };
        MaterialInstance wood = new() { Handle = new AssetHandle<Material>(25) };
        MaterialSet set = sets.Add(stone);

        MaterialSet changed = sets.With(set, 1, wood);

        Assert.Equal([wood], sets.Get(changed)[1..]);
    }

    [Fact]
    public void WithKeepsTheOtherSlots()
    {
        MaterialSets sets = new();
        MaterialInstance stone = new() { Handle = new AssetHandle<Material>(34) };
        MaterialInstance wood = new() { Handle = new AssetHandle<Material>(35) };
        MaterialSet set = sets.Add(stone);

        MaterialSet changed = sets.With(set, 1, wood);

        Assert.Equal(stone, sets.GetSlot(changed, 0));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(MaterialSet.Capacity)]
    public void WithThrowsForASlotOutsideTheCapacity(int slot)
    {
        MaterialSets sets = new();
        MaterialSet set = MaterialSet.None;

        Assert.Throws<ArgumentOutOfRangeException>(() => sets.With(set, slot, default));
    }

    [Fact]
    public void SetsWithOtherSlotsAreNotEqual()
    {
        MaterialSets sets = new();
        MaterialSet stone = sets.Add(new MaterialInstance { Handle = new AssetHandle<Material>(26) });

        MaterialSet wood = sets.Add(new MaterialInstance { Handle = new AssetHandle<Material>(27) });

        Assert.NotEqual(stone, wood);
    }

    [Fact]
    public void ASetMadeInCodeThatNoRendererHoldsIsFreedAfterTwoSweeps()
    {
        MaterialSets sets = new();
        MaterialSet set = sets.Add(new MaterialInstance { Handle = new AssetHandle<Material>(28) });
        sets.FreeUnheld(new HashSet<int>());

        sets.FreeUnheld(new HashSet<int>());

        Assert.Empty(sets.Get(set));
    }

    [Fact]
    public void ASetMadeInCodeStaysForOneSweepAfterItWasMade()
    {
        MaterialSets sets = new();
        MaterialSet set = sets.Add(new MaterialInstance { Handle = new AssetHandle<Material>(29) });

        sets.FreeUnheld(new HashSet<int>());

        Assert.Single(sets.Get(set));
    }

    [Fact]
    public void ASetThatARendererHoldsStaysAfterTheSweeps()
    {
        MaterialSets sets = new();
        MaterialSet set = sets.Add(new MaterialInstance { Handle = new AssetHandle<Material>(30) });
        HashSet<int> held = [set.Id];
        sets.FreeUnheld(held);

        sets.FreeUnheld(held);

        Assert.Single(sets.Get(set));
    }

    [Fact]
    public void ASetReadFromAFileStaysAfterTheSweeps()
    {
        MaterialSets sets = new();
        MaterialSet set = sets.AddFromFile([new MaterialInstance { Handle = new AssetHandle<Material>(31) }]);
        sets.FreeUnheld(new HashSet<int>());

        sets.FreeUnheld(new HashSet<int>());

        Assert.Single(sets.Get(set));
    }

    [Fact]
    public void ASetMadeInCodeWithTheSlotsOfASetFromAFileIsThatSet()
    {
        MaterialSets sets = new();
        MaterialInstance stone = new() { Handle = new AssetHandle<Material>(32) };
        MaterialSet read = sets.AddFromFile([stone]);

        MaterialSet made = sets.Add(stone);

        Assert.Equal(read.Id, made.Id);
    }

    [Fact]
    public void AFileWithTheSlotsOfASetMadeInCodeGivesThatSet()
    {
        MaterialSets sets = new();
        MaterialInstance stone = new() { Handle = new AssetHandle<Material>(36) };
        MaterialSet made = sets.Add(stone);

        MaterialSet read = sets.AddFromFile([stone]);

        Assert.Equal(made, read);
    }

    [Fact]
    public void ASetMadeInCodeThatAFileGivesTooStaysAfterTheSweeps()
    {
        MaterialSets sets = new();
        MaterialInstance stone = new() { Handle = new AssetHandle<Material>(37) };
        MaterialSet made = sets.Add(stone);
        sets.AddFromFile([stone]);
        sets.FreeUnheld(new HashSet<int>());

        sets.FreeUnheld(new HashSet<int>());

        Assert.Single(sets.Get(made));
    }

    [Fact]
    public void ASetThatWasFreedIsMadeAgain()
    {
        MaterialSets sets = new();
        MaterialInstance stone = new() { Handle = new AssetHandle<Material>(38) };
        sets.Add(stone);
        sets.FreeUnheld(new HashSet<int>());
        sets.FreeUnheld(new HashSet<int>());

        MaterialSet again = sets.Add(stone);

        Assert.Equal(stone, sets.GetSlot(again, 0));
    }

    [Fact]
    public void ASetThatAFileGivesWhileASweepWouldFreeItIsKept()
    {
        MaterialSets sets = new();
        HashSet<int> none = [];
        List<MaterialSet> read = [];

        // Each turn, one thread reads the list of a set made in code while this thread sweeps it away.
        for (ulong id = 1; id <= 500; id++)
        {
            MaterialInstance stone = new() { Handle = new AssetHandle<Material>(id) };
            sets.Add(stone);
            sets.FreeUnheld(none);
            Parallel.Invoke(() => sets.FreeUnheld(none), () => read.Add(sets.AddFromFile([stone])));
        }

        Assert.All(read, set => Assert.Single(sets.Get(set)));
    }

    [Fact]
    public void TwoRunsShareNoSet()
    {
        using TestRun first = new();
        using TestRun second = new();
        first.Get<World>().MaterialSets.Add(new MaterialInstance { Handle = new AssetHandle<Material>(45) });

        int held = second.Get<World>().MaterialSets.Count;

        Assert.Equal(0, held);
    }

    // Sets the tint of the first slot to the index of each frame, and sweeps the sets that no renderer holds.
    private static MaterialSet ChangeTintEachFrame(MaterialSets sets, MaterialSet held, int first, int end)
    {
        HashSet<int> renderers = [];
        for (int frame = first; frame < end; frame++)
        {
            MaterialInstance slot = sets.GetSlot(held, 0);
            slot.Overrides["tint"] = new MaterialParam { X = frame };
            held = sets.With(held, 0, slot);
            renderers.Clear();
            renderers.Add(held.Id);
            sets.FreeUnheld(renderers);
        }

        return held;
    }
}
