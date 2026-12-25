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
    private readonly MaterialSets _sets = new();

    [Fact]
    public void AnOverrideChangedEveryFrameKeepsTheStoreFlat()
    {
        MaterialSet held = _sets.Add(new MaterialInstance { Handle = new AssetHandle<Material>(7) });
        held = ChangeTintEachFrame(held, 0, 11);
        int settled = _sets.Count;

        ChangeTintEachFrame(held, 11, 100);

        Assert.Equal(settled, _sets.Count);
    }

    [Fact]
    public void AnOverrideChangedEveryFrameHasTheValueOfTheLastFrame()
    {
        MaterialSet held = _sets.Add(new MaterialInstance { Handle = new AssetHandle<Material>(33) });

        held = ChangeTintEachFrame(held, 0, 100);

        Assert.Equal(99, _sets.GetSlot(held, 0).Overrides["tint"].X);
    }

    [Fact]
    public void EqualSlotsAreOneSet()
    {
        MaterialInstance stone = new() { Handle = new AssetHandle<Material>(8) };
        MaterialSet first = _sets.Add(stone);

        MaterialSet second = _sets.With(MaterialSet.Empty, 0, stone);

        Assert.Equal(first.Id, second.Id);
    }

    [Fact]
    public void AddGivesTheEmptySetForNoSlots()
    {
        MaterialSet set = _sets.Add();

        Assert.Equal(MaterialSet.Empty, set);
    }

    [Fact]
    public void AddLeavesOutTheEmptySlotsAtTheEnd()
    {
        MaterialInstance stone = new() { Handle = new AssetHandle<Material>(20) };

        MaterialSet set = _sets.Add(stone, default, default);

        Assert.Single(_sets.Get(set));
    }

    [Fact]
    public void AddKeepsAnEmptySlotBeforeASlotThatIsSet()
    {
        MaterialInstance stone = new() { Handle = new AssetHandle<Material>(21) };

        MaterialSet set = _sets.Add(default, stone);

        Assert.Equal(stone, _sets.GetSlot(set, 1));
    }

    [Fact]
    public void AddThrowsForMoreSlotsThanTheCapacity()
    {
        MaterialInstance[] slots = new MaterialInstance[MaterialSet.Capacity + 1];
        Array.Fill(slots, new MaterialInstance { Handle = new AssetHandle<Material>(22) });

        Assert.Throws<ArgumentException>(() => _sets.Add(slots));
    }

    [Fact]
    public void ASlotPastTheEndIsTheEmptySlot()
    {
        MaterialSet set = _sets.Add(new MaterialInstance { Handle = new AssetHandle<Material>(23) });

        MaterialInstance slot = _sets.GetSlot(set, 5);

        Assert.Equal(default, slot);
    }

    [Fact]
    public void WithSetsTheSlot()
    {
        MaterialInstance stone = new() { Handle = new AssetHandle<Material>(24) };
        MaterialInstance wood = new() { Handle = new AssetHandle<Material>(25) };
        MaterialSet set = _sets.Add(stone);

        MaterialSet changed = _sets.With(set, 1, wood);

        Assert.Equal([wood], _sets.Get(changed)[1..]);
    }

    [Fact]
    public void WithKeepsTheOtherSlots()
    {
        MaterialInstance stone = new() { Handle = new AssetHandle<Material>(34) };
        MaterialInstance wood = new() { Handle = new AssetHandle<Material>(35) };
        MaterialSet set = _sets.Add(stone);

        MaterialSet changed = _sets.With(set, 1, wood);

        Assert.Equal(stone, _sets.GetSlot(changed, 0));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(MaterialSet.Capacity)]
    public void WithThrowsForASlotOutsideTheCapacity(int slot)
    {
        MaterialSet set = MaterialSet.Empty;

        Assert.Throws<ArgumentOutOfRangeException>(() => _sets.With(set, slot, default));
    }

    [Fact]
    public void SetsWithOtherSlotsAreNotEqual()
    {
        MaterialSet stone = _sets.Add(new MaterialInstance { Handle = new AssetHandle<Material>(26) });

        MaterialSet wood = _sets.Add(new MaterialInstance { Handle = new AssetHandle<Material>(27) });

        Assert.NotEqual(stone, wood);
    }

    [Fact]
    public void ASetMadeInCodeThatNoRendererHoldsIsFreedAfterTwoSweeps()
    {
        MaterialSet set = _sets.Add(new MaterialInstance { Handle = new AssetHandle<Material>(28) });
        _sets.Sweep(new HashSet<int>());

        _sets.Sweep(new HashSet<int>());

        Assert.Empty(_sets.Get(set));
    }

    [Fact]
    public void ASetMadeInCodeStaysForOneSweepAfterItWasMade()
    {
        MaterialSet set = _sets.Add(new MaterialInstance { Handle = new AssetHandle<Material>(29) });

        _sets.Sweep(new HashSet<int>());

        Assert.Single(_sets.Get(set));
    }

    [Fact]
    public void ASetThatARendererHoldsStaysAfterTheSweeps()
    {
        MaterialSet set = _sets.Add(new MaterialInstance { Handle = new AssetHandle<Material>(30) });
        HashSet<int> held = [set.Id];
        _sets.Sweep(held);

        _sets.Sweep(held);

        Assert.Single(_sets.Get(set));
    }

    [Fact]
    public void ASetReadFromAFileStaysAfterTheSweeps()
    {
        MaterialSet set = _sets.AddFromFile([new MaterialInstance { Handle = new AssetHandle<Material>(31) }]);
        _sets.Sweep(new HashSet<int>());

        _sets.Sweep(new HashSet<int>());

        Assert.Single(_sets.Get(set));
    }

    [Fact]
    public void ASetMadeInCodeWithTheSlotsOfASetFromAFileIsThatSet()
    {
        MaterialInstance stone = new() { Handle = new AssetHandle<Material>(32) };
        MaterialSet read = _sets.AddFromFile([stone]);

        MaterialSet made = _sets.Add(stone);

        Assert.Equal(read.Id, made.Id);
    }

    [Fact]
    public void AFileWithTheSlotsOfASetMadeInCodeGivesThatSet()
    {
        MaterialInstance stone = new() { Handle = new AssetHandle<Material>(36) };
        MaterialSet made = _sets.Add(stone);

        MaterialSet read = _sets.AddFromFile([stone]);

        Assert.Equal(made, read);
    }

    [Fact]
    public void ASetMadeInCodeThatAFileGivesTooStaysAfterTheSweeps()
    {
        MaterialInstance stone = new() { Handle = new AssetHandle<Material>(37) };
        MaterialSet made = _sets.Add(stone);
        _sets.AddFromFile([stone]);
        _sets.Sweep(new HashSet<int>());

        _sets.Sweep(new HashSet<int>());

        Assert.Single(_sets.Get(made));
    }

    [Fact]
    public void ASetThatWasFreedIsMadeAgain()
    {
        MaterialInstance stone = new() { Handle = new AssetHandle<Material>(38) };
        _sets.Add(stone);
        _sets.Sweep(new HashSet<int>());
        _sets.Sweep(new HashSet<int>());

        MaterialSet again = _sets.Add(stone);

        Assert.Equal(stone, _sets.GetSlot(again, 0));
    }

    [Fact]
    public void ASetThatAFileGivesWhileASweepWouldFreeItIsKept()
    {
        HashSet<int> none = [];
        List<MaterialSet> read = [];

        // Each turn, one thread reads the list of a set made in code while this thread sweeps it away.
        for (ulong id = 1; id <= 500; id++)
        {
            MaterialInstance stone = new() { Handle = new AssetHandle<Material>(id) };
            _sets.Add(stone);
            _sets.Sweep(none);
            Parallel.Invoke(() => _sets.Sweep(none), () => read.Add(_sets.AddFromFile([stone])));
        }

        Assert.All(read, set => Assert.Single(_sets.Get(set)));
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
    private MaterialSet ChangeTintEachFrame(MaterialSet held, int first, int end)
    {
        HashSet<int> renderers = [];
        for (int frame = first; frame < end; frame++)
        {
            MaterialInstance slot = _sets.GetSlot(held, 0);
            slot.Overrides["tint"] = new MaterialParam { X = frame };
            held = _sets.With(held, 0, slot);
            renderers.Clear();
            renderers.Add(held.Id);
            _sets.Sweep(renderers);
        }

        return held;
    }
}
