using System.Collections;
using System.Collections.Immutable;
using System.Linq;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Media;
using Magic.Resources.Components;
using Magic.Testing;
using Xunit;

namespace Magic.Tests.Ecs.Components;

/// <summary>
/// The material sets of a run: equal slots are one set, and the sets made in code that no renderer holds any more are
/// freed.
/// </summary>
public sealed class MaterialSetsTests
{
    [Fact]
    public void AnOverrideChangedEveryFrameFreesTheSetsOfTheFramesBefore()
    {
        FakeTime time = new();
        MaterialSets sets = new(time);
        MaterialSet first = sets.Add(new MaterialInstance { Handle = new AssetHandle<Material>(7) });
        MaterialSet early = ChangeTintEachFrame(sets, time, first, 0, 11);

        ChangeTintEachFrame(sets, time, early, 11, 100);

        Assert.Empty(sets.Get(early));
    }

    [Fact]
    public void AnOverrideChangedEveryFrameHasTheValueOfTheLastFrame()
    {
        FakeTime time = new();
        MaterialSets sets = new(time);
        MaterialSet held = sets.Add(new MaterialInstance { Handle = new AssetHandle<Material>(33) });

        held = ChangeTintEachFrame(sets, time, held, 0, 100);

        Assert.Equal(99, sets.GetSlot(held, 0).Overrides["tint"].X);
    }

    [Fact]
    public void EqualSlotsAreOneSet()
    {
        MaterialSets sets = new(new FakeTime());
        MaterialInstance stone = new() { Handle = new AssetHandle<Material>(8) };
        MaterialSet first = sets.Add(stone);

        MaterialSet second = sets.With(MaterialSet.None, 0, stone);

        Assert.Equal(first.Id, second.Id);
    }

    [Fact]
    public void AddGivesNoneForNoSlots()
    {
        MaterialSets sets = new(new FakeTime());

        MaterialSet set = sets.Add();

        Assert.Equal(MaterialSet.None, set);
    }

    [Fact]
    public void AddLeavesOutTheEmptySlotsAtTheEnd()
    {
        MaterialSets sets = new(new FakeTime());
        MaterialInstance stone = new() { Handle = new AssetHandle<Material>(20) };

        MaterialSet set = sets.Add(stone, default, default);

        Assert.Single(sets.Get(set));
    }

    [Fact]
    public void AddKeepsAnEmptySlotBeforeASlotThatIsSet()
    {
        MaterialSets sets = new(new FakeTime());
        MaterialInstance stone = new() { Handle = new AssetHandle<Material>(21) };

        MaterialSet set = sets.Add(default, stone);

        Assert.Equal(stone, sets.GetSlot(set, 1));
    }

    [Fact]
    public void AddThrowsForMoreSlotsThanTheCapacity()
    {
        MaterialSets sets = new(new FakeTime());
        MaterialInstance[] slots = new MaterialInstance[MaterialSet.Capacity + 1];
        Array.Fill(slots, new MaterialInstance { Handle = new AssetHandle<Material>(22) });

        Assert.Throws<ArgumentException>(() => sets.Add(slots));
    }

    [Fact]
    public void ASlotPastTheEndIsTheEmptySlot()
    {
        MaterialSets sets = new(new FakeTime());
        MaterialSet set = sets.Add(new MaterialInstance { Handle = new AssetHandle<Material>(23) });

        MaterialInstance slot = sets.GetSlot(set, 5);

        Assert.Equal(default, slot);
    }

    [Fact]
    public void WithSetsTheSlot()
    {
        MaterialSets sets = new(new FakeTime());
        MaterialInstance stone = new() { Handle = new AssetHandle<Material>(24) };
        MaterialInstance wood = new() { Handle = new AssetHandle<Material>(25) };
        MaterialSet set = sets.Add(stone);

        MaterialSet changed = sets.With(set, 1, wood);

        Assert.Equal([wood], sets.Get(changed)[1..]);
    }

    [Fact]
    public void WithKeepsTheOtherSlots()
    {
        MaterialSets sets = new(new FakeTime());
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
        MaterialSets sets = new(new FakeTime());
        MaterialSet set = MaterialSet.None;

        Assert.Throws<ArgumentOutOfRangeException>(() => sets.With(set, slot, default));
    }

    [Fact]
    public void SetsWithOtherSlotsAreNotEqual()
    {
        MaterialSets sets = new(new FakeTime());
        MaterialSet stone = sets.Add(new MaterialInstance { Handle = new AssetHandle<Material>(26) });

        MaterialSet wood = sets.Add(new MaterialInstance { Handle = new AssetHandle<Material>(27) });

        Assert.NotEqual(stone, wood);
    }

    [Fact]
    public void ASetMadeInCodeThatNoRendererHoldsIsFreedAfterTwoSweeps()
    {
        FakeTime time = new();
        MaterialSets sets = new(time);
        MaterialSet set = sets.Add(new MaterialInstance { Handle = new AssetHandle<Material>(28) });
        Sweep(sets, time);

        Sweep(sets, time);

        Assert.Empty(sets.Get(set));
    }

    [Fact]
    public void ASetMadeInCodeStaysForOneSweepAfterItWasMade()
    {
        FakeTime time = new();
        MaterialSets sets = new(time);
        MaterialSet set = sets.Add(new MaterialInstance { Handle = new AssetHandle<Material>(29) });

        Sweep(sets, time);

        Assert.Single(sets.Get(set));
    }

    [Fact]
    public void ASetThatARendererHoldsStaysAfterTheSweeps()
    {
        FakeTime time = new();
        MaterialSets sets = new(time);
        MaterialSet set = sets.Add(new MaterialInstance { Handle = new AssetHandle<Material>(30) });
        Sweep(sets, time, set);

        Sweep(sets, time, set);

        Assert.Single(sets.Get(set));
    }

    [Fact]
    public void ASetReadFromAFileStaysAfterTheSweeps()
    {
        FakeTime time = new();
        MaterialSets sets = new(time);
        MaterialSet set = sets.AddFromFile([new MaterialInstance { Handle = new AssetHandle<Material>(31) }]);
        Sweep(sets, time);

        Sweep(sets, time);

        Assert.Single(sets.Get(set));
    }

    [Fact]
    public void ASetMadeInCodeWithTheSlotsOfASetFromAFileIsThatSet()
    {
        MaterialSets sets = new(new FakeTime());
        MaterialInstance stone = new() { Handle = new AssetHandle<Material>(32) };
        MaterialSet read = sets.AddFromFile([stone]);

        MaterialSet made = sets.Add(stone);

        Assert.Equal(read.Id, made.Id);
    }

    [Fact]
    public void AFileWithTheSlotsOfASetMadeInCodeGivesThatSet()
    {
        MaterialSets sets = new(new FakeTime());
        MaterialInstance stone = new() { Handle = new AssetHandle<Material>(36) };
        MaterialSet made = sets.Add(stone);

        MaterialSet read = sets.AddFromFile([stone]);

        Assert.Equal(made, read);
    }

    [Fact]
    public void ASetMadeInCodeThatAFileGivesTooStaysAfterTheSweeps()
    {
        FakeTime time = new();
        MaterialSets sets = new(time);
        MaterialInstance stone = new() { Handle = new AssetHandle<Material>(37) };
        MaterialSet made = sets.Add(stone);
        sets.AddFromFile([stone]);
        Sweep(sets, time);

        Sweep(sets, time);

        Assert.Single(sets.Get(made));
    }

    [Fact]
    public void ASetThatWasFreedIsMadeAgain()
    {
        FakeTime time = new();
        MaterialSets sets = new(time);
        MaterialInstance stone = new() { Handle = new AssetHandle<Material>(38) };
        sets.Add(stone);
        Sweep(sets, time);
        Sweep(sets, time);

        MaterialSet again = sets.Add(stone);

        Assert.Equal(stone, sets.GetSlot(again, 0));
    }

    [Fact]
    public void ASetThatAFileGivesWhileASweepWouldFreeItIsKept()
    {
        FakeTime time = new();
        MaterialSets sets = new(time);
        MaterialInstance stone = new() { Handle = new AssetHandle<Material>(39) };
        MaterialSet made = sets.Add(stone);
        Sweep(sets, time);

        // The file is read after the sweep starts, and before it frees the set.
        Sweep(sets, time, new RendererEcs([], () => sets.AddFromFile([stone])));

        Assert.Single(sets.Get(made));
    }

    // Sets the tint of the first slot to the index of each frame, and sweeps the sets that no renderer holds.
    private static MaterialSet ChangeTintEachFrame(
        MaterialSets sets,
        FakeTime time,
        MaterialSet held,
        int first,
        int end
    )
    {
        for (int frame = first; frame < end; frame++)
        {
            MaterialInstance slot = sets.GetSlot(held, 0);
            slot.Overrides["tint"] = new MaterialParam { X = frame };
            held = sets.With(held, 0, slot);
            Sweep(sets, time, held);
        }

        return held;
    }

    // Lets the time and the frames between two sweeps pass, so that one sweep runs, with one renderer for each set of
    // held.
    private static void Sweep(MaterialSets sets, FakeTime time, params ReadOnlySpan<MaterialSet> held) =>
        Sweep(sets, time, new RendererEcs([.. held.ToArray().Select(static set => new Renderer { Materials = set })]));

    private static void Sweep(MaterialSets sets, FakeTime time, RendererEcs ecs)
    {
        time.Advance(TimeSpan.FromSeconds(1));
        for (int frame = 0; frame < 3; frame++)
        {
            sets.SweepIfDue(ecs);
        }
    }

    // An ECS that holds only renderers, in one chunk, and that nothing changes. It runs a function when it is asked for
    // them, so that a test does something in the middle of a sweep.
    private sealed class RendererEcs(Renderer[] renderers, Action? whenAsked = null) : IEcs
    {
        public EcsQuery<EcsChunk<T1>> Query<T1>()
            where T1 : unmanaged, IComponent
        {
            whenAsked?.Invoke();

            return new(new Chunk<T1>((T1[])(object)renderers), 0);
        }

        public Entity Create(ReadOnlySpan<IComponent> components) => throw new NotSupportedException();

        public void CreateMany(ReadOnlySpan<ImmutableArray<IComponent>> entities, Span<Entity> created) =>
            throw new NotSupportedException();

        public void DestroyMany(ReadOnlySpan<Entity> entities) => throw new NotSupportedException();

        public void Destroy(Entity entity) => throw new NotSupportedException();

        public bool IsAlive(Entity entity) => throw new NotSupportedException();

        public IComponent[] GetComponents(Entity entity) => throw new NotSupportedException();

        public void Set<T>(Entity entity, in T component)
            where T : unmanaged, IComponent => throw new NotSupportedException();

        public void Set(Entity entity, ReadOnlySpan<IComponent> components) => throw new NotSupportedException();

        public ref readonly T Get<T>(Entity entity)
            where T : unmanaged, IComponent => throw new NotSupportedException();

        public ref T Mutate<T>(Entity entity)
            where T : unmanaged, IComponent => throw new NotSupportedException();

        public bool Has<T>(Entity entity)
            where T : unmanaged, IComponent => throw new NotSupportedException();

        public void Remove<T>(Entity entity)
            where T : unmanaged, IComponent => throw new NotSupportedException();

        public EcsQuery<EcsChunk> Query() => throw new NotSupportedException();

        public EcsQuery<EcsChunk<T1, T2>> Query<T1, T2>()
            where T1 : unmanaged, IComponent
            where T2 : unmanaged, IComponent => throw new NotSupportedException();

        public EcsQuery<EcsMutableChunk<T1>> Mutate<T1>()
            where T1 : unmanaged, IComponent => throw new NotSupportedException();

        public EcsQuery<EcsMutableChunk<T1, T2>> Mutate<T1, T2>()
            where T1 : unmanaged, IComponent
            where T2 : unmanaged, IComponent => throw new NotSupportedException();

        public void MutateParallel<TState, T1>(in TState state, EcsChunkRun<TState, EcsMutableChunk<T1>> run)
            where T1 : unmanaged, IComponent => throw new NotSupportedException();

        public void MutateParallel<TState, T1, T2>(in TState state, EcsChunkRun<TState, EcsMutableChunk<T1, T2>> run)
            where T1 : unmanaged, IComponent
            where T2 : unmanaged, IComponent => throw new NotSupportedException();
    }

    // The one chunk of a query, and the walk over it. An iterator method cannot give a ref struct.
    private sealed class Chunk<T1>(T1[] components) : IEnumerable<EcsChunk<T1>>
        where T1 : unmanaged, IComponent
    {
        public IEnumerator<EcsChunk<T1>> GetEnumerator() => new Walk<T1>(components);

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed class Walk<T1>(T1[] components) : IEnumerator<EcsChunk<T1>>
        where T1 : unmanaged, IComponent
    {
        private bool _isStarted;

        public EcsChunk<T1> Current => new(new Entity[components.Length], components, 0);

        object IEnumerator.Current => throw new NotSupportedException();

        public void Dispose() { }

        public bool MoveNext() => !_isStarted && (_isStarted = true);

        public void Reset() => _isStarted = false;
    }
}
