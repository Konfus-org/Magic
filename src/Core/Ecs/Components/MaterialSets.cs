using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics;
using Magic.Media;
using Magic.Utils;

namespace Magic.Ecs.Components;

/// <summary>
/// The lists of materials that the <see cref="MaterialSet"/>s of one run name.
/// </summary>
/// <remarks>
/// <para>
/// It holds each list one time, and no one changes a list, so each renderer with the same list shares it. To change a
/// slot, put back the set that has it:
/// <c>renderer.Materials = world.MaterialSets.With(renderer.Materials, 0, slot)</c>.
/// </para>
/// <para>
/// It keeps the lists read from a file until the run ends. It frees a list made in code when no renderer held it for a
/// time, so a set that is kept anywhere but in a renderer can come back empty.
/// </para>
/// <para>
/// Any thread adds and reads: the importers read files on workers, and the render thread reads the lists that it
/// draws. Only the game thread frees.
/// </para>
/// </remarks>
public sealed class MaterialSets
{
    // The shortest time between two sweeps.
    private static readonly TimeSpan _sweepInterval = TimeSpan.FromSeconds(0.25);

    // The lists by the number of their set. 0, the number of MaterialSet.None, is none of them.
    private readonly ConcurrentDictionary<int, Stored> _byId = [];

    // The same lists by their slots, so that equal slots are one set.
    private readonly ConcurrentDictionary<Slots, Stored> _bySlots = [];

    // The lists made in code, by the number of their set: those that a sweep can free.
    private readonly ConcurrentDictionary<int, Stored> _made = [];

    // The sets that live renderers hold, gathered for a sweep. Game thread.
    private readonly HashSet<int> _held = [];

    private int _lastId;

    // How many sweeps ran. The game thread writes it.
    private volatile int _sweeps;

    // Game thread.
    private long _sweptTimestamp = Stopwatch.GetTimestamp();

    // Game thread.
    private int _framesSinceSweep;

    internal MaterialSets() { }

    /// <summary>
    /// How many lists the run holds.
    /// </summary>
    internal int Count => _byId.Count;

    /// <summary>
    /// Returns the set of <paramref name="instances"/>, by slot.
    /// </summary>
    /// <remarks>
    /// It takes at most <see cref="MaterialSet.Capacity"/> instances, and leaves out the empty slots after the last
    /// filled slot.
    /// </remarks>
    public MaterialSet Add(params ReadOnlySpan<MaterialInstance> instances) => Add(instances, _sweeps);

    /// <summary>
    /// Every slot of <paramref name="set"/>, up to the last filled one.
    /// </summary>
    public ImmutableArray<MaterialInstance> Get(MaterialSet set) =>
        _byId.TryGetValue(set.Id, out Stored? stored) ? stored.Slots.All : [];

    /// <summary>
    /// The instance in <paramref name="slot"/> of <paramref name="set"/>, an empty one past the last filled slot.
    /// </summary>
    public MaterialInstance GetSlot(MaterialSet set, int slot)
    {
        ImmutableArray<MaterialInstance> all = Get(set);

        return (uint)slot < (uint)all.Length ? all[slot] : default;
    }

    /// <summary>
    /// The set that is <paramref name="set"/> with <paramref name="slot"/> holding <paramref name="instance"/>.
    /// </summary>
    public MaterialSet With(MaterialSet set, int slot, MaterialInstance instance)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(slot);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(slot, MaterialSet.Capacity);

        ImmutableArray<MaterialInstance> all = Get(set);
        Span<MaterialInstance> slots = stackalloc MaterialInstance[Math.Max(all.Length, slot + 1)];
        all.AsSpan().CopyTo(slots);
        slots[slot] = instance;

        return Add(slots);
    }

    /// <summary>
    /// The set of <paramref name="instances"/> as a file gives them, kept until the run ends.
    /// </summary>
    internal MaterialSet AddFromFile(ReadOnlySpan<MaterialInstance> instances) => Add(instances, Stored.Kept);

    /// <summary>
    /// Frees the lists made in code that no live renderer held since the sweep before.
    /// </summary>
    /// <remarks>
    /// It sweeps a few times a second and at least 3 frames apart, so no frame that is still in drawing holds a freed
    /// list. Call it on the game thread, once a frame, between the hooks of the gems.
    /// </remarks>
    internal void SweepIfDue(IEcs ecs)
    {
        _framesSinceSweep++;
        if (_framesSinceSweep < 3 || Stopwatch.GetElapsedTime(_sweptTimestamp) < _sweepInterval || _made.IsEmpty)
            return;

        _held.Clear();
        int last = 0;
        foreach (EcsChunk<Renderer> chunk in ecs.Query<Renderer>())
        {
            last = AddHeld(chunk.First, last);
        }

        FreeUnheld(_held);
    }

    /// <summary>
    /// Frees the lists made in code that are not in <paramref name="held"/> now, were not at the sweep before, and were
    /// not asked for since.
    /// </summary>
    internal void FreeUnheld(IReadOnlySet<int> held)
    {
        _framesSinceSweep = 0;
        _sweptTimestamp = Stopwatch.GetTimestamp();
        int sweep = ++_sweeps;
        foreach ((int id, Stored stored) in _made)
        {
            // A file gave the same list after code made it.
            if (stored.IsKept)
                _made.TryRemove(id, out _);
            else if (held.Contains(id))
                stored.TryUse(sweep);
            else if (stored.TryFree(sweep - 1))
            {
                _made.TryRemove(id, out _);
                _bySlots.TryRemove(KeyValuePair.Create(stored.Slots, stored));
                _byId.TryRemove(id, out _);
            }
        }
    }

    private static Slots ToSlots(ReadOnlySpan<MaterialInstance> instances)
    {
        int count = instances.Length;
        while (count > 0 && instances[count - 1].Handle == AssetHandle<Material>.None)
        {
            count--;
        }

        if (count > MaterialSet.Capacity)
        {
            throw new ArgumentException(
                $"A material set holds at most {MaterialSet.Capacity} slots, not {count}.",
                nameof(instances)
            );
        }

        ReadOnlySpan<MaterialInstance> filled = instances[..count];

        return new([.. filled], SpanHash.Compute(filled));
    }

    private MaterialSet Add(ReadOnlySpan<MaterialInstance> instances, int use)
    {
        Slots slots = ToSlots(instances);
        if (slots.All.IsEmpty)
            return MaterialSet.None;

        while (true)
        {
            Stored stored = _bySlots.GetOrAdd(
                slots,
                static (slots, sets) => new Stored(Interlocked.Increment(ref sets._lastId), slots),
                this
            );
            if (!stored.TryUse(use))
            {
                // A sweep frees this list now, so the next turn makes a new one.
                _bySlots.TryRemove(KeyValuePair.Create(slots, stored));

                continue;
            }

            // Only the list that _bySlots took gets here, so one that lost a race against an equal list goes.
            _byId.TryAdd(stored.Id, stored);
            if (!stored.IsKept)
                _made.TryAdd(stored.Id, stored);

            return new MaterialSet(stored.Id);
        }
    }

    // Adds the set of each renderer to _held, and returns the last id. Renderers placed together mostly hold the same
    // set, so each run of one id is looked up once.
    private int AddHeld(ReadOnlySpan<Renderer> renderers, int last)
    {
        foreach (Renderer renderer in renderers)
        {
            int id = renderer.Materials.Id;
            if (id == last)
                continue;

            _held.Add(id);
            last = id;
        }

        return last;
    }

    // The slots of a set, compared by what they hold, with the hash code of it.
    private readonly struct Slots(ImmutableArray<MaterialInstance> all, int hash) : IEquatable<Slots>
    {
        private readonly int _hash = hash;

        public ImmutableArray<MaterialInstance> All { get; } = all;

        public bool Equals(Slots other) => _hash == other._hash && All.AsSpan().SequenceEqual(other.All.AsSpan());

        public override bool Equals(object? obj) => obj is Slots other && Equals(other);

        public override int GetHashCode() => _hash;
    }

    // A list, and its last use: the last sweep at which a renderer held it or something asked for it. A use and a free
    // swap that one value, so a list that any thread asks for is never one that the sweep frees at the same time.
    private sealed class Stored(int id, Slots slots)
    {
        // The use of a list that a file gave.
        public const int Kept = int.MaxValue;

        private const int Freed = -1;

        private int _lastUse;

        public int Id { get; } = id;

        public Slots Slots { get; } = slots;

        public bool IsKept => Volatile.Read(ref _lastUse) == Kept;

        // Moves the last use up to use; false when the list is freed.
        public bool TryUse(int use)
        {
            int seen = Volatile.Read(ref _lastUse);
            while (seen != Freed && seen < use)
            {
                int before = Interlocked.CompareExchange(ref _lastUse, use, seen);
                if (before == seen)
                    return true;

                seen = before;
            }

            return seen != Freed;
        }

        // Frees the list when its last use is before oldest; false when it is not, or something uses it now.
        public bool TryFree(int oldest)
        {
            int seen = Volatile.Read(ref _lastUse);

            return seen < oldest && Interlocked.CompareExchange(ref _lastUse, Freed, seen) == seen;
        }
    }
}
