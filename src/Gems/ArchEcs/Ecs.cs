using System.Collections;
using System.Collections.Immutable;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Arch.Core;
using Magic.Ecs;
using Magic.Threading;
using Magic.Utils;
using ArchComponentType = Arch.Core.ComponentType;
using ArchEntity = Arch.Core.Entity;
using ArchWorld = Arch.Core.World;
using ComponentType = Magic.Ecs.ComponentType;
using Entity = Magic.Ecs.Entity;

namespace Magic.ArchEcs;

/// <summary>
/// The entity world in one Arch world, on the game thread.
/// </summary>
/// <remarks>
/// Entities are Arch's, bit for bit, and components live in Arch's chunks, so a query gives spans over them and
/// allocates nothing. Arch trusts its caller. Thus this part throws for what Arch would let go wrong silently: a dead
/// entity, a structural change during a loop, or a call from another thread.
/// </remarks>
internal sealed class Ecs : Disposable, IEcs
{
    private readonly ArchWorld _world;

    // Which thread is the game thread, the only one that may change the world.
    private readonly Threads _threads;

    private readonly ComponentTypes _componentTypes;

    // One walk per query, by the type of chunk it hands out, made the first time the query is asked for and reused.
    private readonly Dictionary<Type, object> _queryWalks = [];

    // The column of each component type that the world was given. Game thread.
    private readonly Dictionary<Type, Column> _columns = [];

    // When each chunk was last written, by archetype then by the chunk's index in it: the version written then, none
    // for a chunk never written.
    private readonly Dictionary<Archetype, List<long>> _written = [];

    // How many query loops are open: while any is, an entity's components can't change, as that would move it out
    // from under their spans.
    private int _openLoops;

    // The version a write stamps its chunk with, moved on by each read query so what is written after one is newer.
    private long _version = 1;

    internal Ecs(Threads threads, ComponentTypes componentTypes)
    {
        // An entity becomes Arch's and back by reinterpreting its bits, so an Arch that laid its own out differently
        // would scramble every handle.
        ArchEntity probe = Unsafe.BitCast<Entity, ArchEntity>(new Entity(1, 2, 3));
        if (probe.Id != 1 || probe.WorldId != 2 || probe.Version != 3)
        {
            throw new InvalidOperationException(
                $"Arch lays out its entity as {probe}, not as Magic's (Id, EcsWorld, Version)."
            );
        }

        _threads = threads;
        _componentTypes = componentTypes;
        _world = ArchWorld.Create();
        Track(_world);
    }

    public Entity Create(ReadOnlySpan<IComponent> components)
    {
        ThrowIfCannotChange();
        ArchComponentType[] types = new ArchComponentType[components.Length];
        object[] values = new object[components.Length];
        for (int i = 0; i < components.Length; i++)
        {
            types[i] = GetTypedColumn(components[i].GetType()).Type;
            values[i] = components[i];
        }

        ArchEntity created = _world.Create(types);
        _world.SetRange(created, values);
        Stamp(created);

        return Unsafe.BitCast<ArchEntity, Entity>(created);
    }

    public void CreateMany(ReadOnlySpan<ImmutableArray<IComponent>> entities, Span<Entity> created)
    {
        ThrowIfCannotChange();
        if (created.Length != entities.Length)
            throw new ArgumentException("There is one slot in created for each entity.", nameof(created));

        // Entities with the same components in the same order are one group; the same set in another order is another
        // group, that Arch puts in the same archetype.
        Dictionary<long, List<Group>> groups = [];
        List<Group> order = [];
        for (int i = 0; i < entities.Length; i++)
        {
            ImmutableArray<IComponent> components = entities[i];
            long key = 17;
            foreach (IComponent component in components)
            {
                key = unchecked((key * 31) + GetTypedColumn(component.GetType()).Type.Id + 1);
            }

            if (!groups.TryGetValue(key, out List<Group>? candidates))
                groups[key] = candidates = [];

            Group? found = FindGroup(candidates, components);
            if (found is null)
            {
                found = CreateGroup(components);
                candidates.Add(found);
                order.Add(found);
            }

            found.Members.Add(i);
        }

        foreach (Group group in order)
        {
            CreateEntities(group, entities, created);
        }
    }

    public void DestroyMany(ReadOnlySpan<Entity> entities)
    {
        ThrowIfCannotChange();

        // Destroying moves the last entity of an archetype into the freed place, within the archetype, so every
        // chunk of each archetype that loses an entity is marked written once, here.
        HashSet<Archetype> stamped = [];
        foreach (Entity entity in entities)
        {
            ArchEntity arch = Unsafe.BitCast<Entity, ArchEntity>(entity);
            if (!_world.IsAlive(arch))
                continue;

            Archetype archetype = _world.GetEntityData(arch).Archetype;
            if (stamped.Add(archetype))
                Stamp(archetype);

            _world.Destroy(arch);
        }
    }

    public IComponent[] GetComponents(Entity entity) =>
        [.. _world.GetAllComponents(GetAlive(entity)).Cast<IComponent>()];

    public void Destroy(Entity entity)
    {
        ThrowIfCannotChange();
        ArchEntity alive = GetAlive(entity);

        // The archetype's last entity moves into its place.
        Stamp(alive);
        _world.Destroy(alive);
    }

    public bool IsAlive(Entity entity)
    {
        ThrowIfNotWorldThread();

        return _world.IsAlive(Unsafe.BitCast<Entity, ArchEntity>(entity));
    }

    public void Set<T>(Entity entity, in T component)
        where T : unmanaged, IComponent
    {
        ThrowIfNotWorldThread();
        ArchEntity alive = GetAlive(entity);
        ref T existing = ref _world.TryGetRef<T>(alive, out bool has);
        if (has)
        {
            // Not structural, so it is fine inside a loop.
            existing = component;
            Stamp(alive);

            return;
        }

        ThrowIfCannotChange();
        Stamp(alive);
        _world.Add(alive, component);
        Stamp(alive);
    }

    public void Set(Entity entity, ReadOnlySpan<IComponent> components)
    {
        ThrowIfNotWorldThread();
        ArchEntity alive = GetAlive(entity);
        Stamp(alive);
        foreach (IComponent component in components)
        {
            object[] value = [component];
            if (_world.Has(alive, GetTypedColumn(component.GetType()).Type))
            {
                // Not structural, so it is fine inside a loop.
                _world.SetRange(alive, value);

                continue;
            }

            ThrowIfCannotChange();
            _world.AddRange(alive, value);
        }

        Stamp(alive);
    }

    public ref readonly T Get<T>(Entity entity)
        where T : unmanaged, IComponent
    {
        ThrowIfNotWorldThread();
        ref T component = ref _world.TryGetRef<T>(GetAlive(entity), out bool has);
        if (!has)
            throw new InvalidOperationException($"{entity} has no {typeof(T).Name}.");

        return ref component;
    }

    public ref T Mutate<T>(Entity entity)
        where T : unmanaged, IComponent
    {
        ThrowIfNotWorldThread();
        ArchEntity alive = GetAlive(entity);
        ref T component = ref _world.TryGetRef<T>(alive, out bool has);
        if (!has)
            throw new InvalidOperationException($"{entity} has no {typeof(T).Name}.");

        Stamp(alive);

        return ref component;
    }

    public bool Has<T>(Entity entity)
        where T : unmanaged, IComponent => IsAlive(entity) && _world.Has<T>(Unsafe.BitCast<Entity, ArchEntity>(entity));

    public void Remove<T>(Entity entity)
        where T : unmanaged, IComponent
    {
        ThrowIfNotWorldThread();
        ArchEntity alive = GetAlive(entity);
        if (!_world.Has<T>(alive))
            return;

        ThrowIfCannotChange();
        Stamp(alive);
        _world.Remove<T>(alive);
        Stamp(alive);
    }

    public EcsQuery<EcsChunk> Query() => new(GetWalk(All.Description, static (chunk, _) => All.Cut(chunk)), 0);

    public EcsQuery<EcsChunk<T1>> Query<T1>()
        where T1 : unmanaged, IComponent => new(GetWalk(All<T1>.Description, All<T1>.Cut), _version++);

    public EcsQuery<EcsChunk<T1, T2>> Query<T1, T2>()
        where T1 : unmanaged, IComponent
        where T2 : unmanaged, IComponent => new(GetWalk(All<T1, T2>.Description, All<T1, T2>.Cut), _version++);

    public EcsQuery<EcsMutableChunk<T1>> Mutate<T1>()
        where T1 : unmanaged, IComponent
    {
        IEnumerable<EcsMutableChunk<T1>> walk = GetWalk(
            All<T1>.Description,
            static (chunk, _) => All<T1>.CutMutable(chunk)
        );
        Stamp(All<T1>.Description);

        return new(walk, 0);
    }

    public EcsQuery<EcsMutableChunk<T1, T2>> Mutate<T1, T2>()
        where T1 : unmanaged, IComponent
        where T2 : unmanaged, IComponent
    {
        IEnumerable<EcsMutableChunk<T1, T2>> walk = GetWalk(
            All<T1, T2>.Description,
            static (chunk, _) => All<T1, T2>.CutMutable(chunk)
        );
        Stamp(All<T1, T2>.Description);

        return new(walk, 0);
    }

    public void MutateParallel<TState, T1>(in TState state, EcsChunkRun<TState, EcsMutableChunk<T1>> run)
        where T1 : unmanaged, IComponent =>
        RunParallel(All<T1>.Description, in state, run, static chunk => All<T1>.CutMutable(chunk));

    public void MutateParallel<TState, T1, T2>(in TState state, EcsChunkRun<TState, EcsMutableChunk<T1, T2>> run)
        where T1 : unmanaged, IComponent
        where T2 : unmanaged, IComponent =>
        RunParallel(All<T1, T2>.Description, in state, run, static chunk => All<T1, T2>.CutMutable(chunk));

    // Gets a chunk's live entities as Magic's, because Arch's arrays run past the last entity to the chunk's capacity.
    private static ReadOnlySpan<Entity> GetEntities(Chunk chunk) =>
        MemoryMarshal.Cast<ArchEntity, Entity>(chunk.Entities.AsSpan(0, chunk.Count));

    private static Span<T> GetColumn<T>(Chunk chunk) => chunk.GetArray<T>().AsSpan(0, chunk.Count);

    private static Group? FindGroup(List<Group> candidates, ImmutableArray<IComponent> components)
    {
        foreach (Group candidate in candidates)
        {
            if (candidate.Matches(components))
                return candidate;
        }

        return null;
    }

    // The column of the component struct type, made the first time that the world is given one.
    private Column GetTypedColumn(Type type)
    {
        if (_columns.TryGetValue(type, out Column? column))
            return column;

        Result<ComponentType> declared = _componentTypes.Find(type);
        if (!declared.Ok)
        {
            throw new InvalidOperationException(
                $"{type.Name} is not a declared component: declare it in Register of its gem with "
                    + $"Component(JsonTypes.Default.{type.Name})."
            );
        }

        column = Column.Create(declared.Value);
        _columns[type] = column;

        return column;
    }

    private Group CreateGroup(ImmutableArray<IComponent> components)
    {
        ArchComponentType[] types = new ArchComponentType[components.Length];
        Type[] clrTypes = new Type[components.Length];
        for (int i = 0; i < types.Length; i++)
        {
            clrTypes[i] = components[i].GetType();
            types[i] = GetTypedColumn(clrTypes[i]).Type;
        }

        return new Group(types, clrTypes);
    }

    // Creates the entities of the group, each in its slot of created.
    private void CreateEntities(Group group, ReadOnlySpan<ImmutableArray<IComponent>> entities, Span<Entity> created)
    {
        Archetype? archetype = null;
        int lastChunk = -1;
        foreach (int member in group.Members)
        {
            ArchEntity entity = _world.Create(group.Types);
            EntityData data = _world.GetEntityData(entity);
            archetype ??= data.Archetype;
            if (data.Slot.ChunkIndex != lastChunk)
            {
                lastChunk = data.Slot.ChunkIndex;
                Stamp(archetype, lastChunk);
            }

            Chunk chunk = archetype.GetChunk(data.Slot.ChunkIndex);
            ImmutableArray<IComponent> components = entities[member];
            for (int i = 0; i < components.Length; i++)
            {
                Array column = chunk.GetArray(group.Types[i]);
                GetTypedColumn(group.ClrTypes[i]).Write(column, data.Slot.Index, components[i]);
            }

            created[member] = Unsafe.BitCast<ArchEntity, Entity>(entity);
        }
    }

    private IEnumerable<TChunk> GetWalk<TChunk>(in QueryDescription description, Func<Chunk, long, TChunk> cut)
        where TChunk : allows ref struct
    {
        ThrowIfNotWorldThread();
        ref object? walk = ref CollectionsMarshal.GetValueRefOrAddDefault(_queryWalks, typeof(TChunk), out _);
        walk ??= new Walk<TChunk>(this, description, cut);

        return (Walk<TChunk>)walk;
    }

    // The chunks are gathered first, because a worker thread cannot walk the world. They stay current: a structural
    // change throws while the run is open, as it does during a loop.
    private void RunParallel<TState, TChunk>(
        in QueryDescription description,
        in TState state,
        EcsChunkRun<TState, TChunk> run,
        Func<Chunk, TChunk> cut
    )
        where TChunk : allows ref struct
    {
        ThrowIfNotWorldThread();
        if (_openLoops != 0)
        {
            throw new InvalidOperationException(
                "A parallel run cannot start while a query's loop is open: run it once the loop ends."
            );
        }

        List<Chunk> chunks = [];
        foreach (Archetype archetype in _world.Query(in description).GetArchetypeIterator())
        {
            for (int index = 0; index < archetype.ChunkCount; index++)
            {
                chunks.Add(archetype.GetChunk(index));
            }
        }

        Stamp(in description);

        // The run holds the state, because a function the workers share cannot take it by reference.
        TState held = state;
        _openLoops++;
        try
        {
            Parallel.For(0, chunks.Count, index => run(in held, cut(chunks[index])));
        }
        finally
        {
            _openLoops--;
        }
    }

    private long GetWritten(Archetype archetype, int chunk) =>
        _written.TryGetValue(archetype, out List<long>? stamps) && chunk < stamps.Count ? stamps[chunk] : 0;

    // Marks the chunk entity is in as written now.
    private void Stamp(ArchEntity entity)
    {
        EntityData data = _world.GetEntityData(entity);
        Stamp(data.Archetype, data.Slot.ChunkIndex);
    }

    // Marks every chunk description matches as written now.
    private void Stamp(in QueryDescription description)
    {
        foreach (Archetype archetype in _world.Query(in description).GetArchetypeIterator())
        {
            Stamp(archetype);
        }
    }

    // Marks every chunk of archetype as written now.
    private void Stamp(Archetype archetype)
    {
        for (int index = 0; index < archetype.ChunkCount; index++)
        {
            Stamp(archetype, index);
        }
    }

    private void Stamp(Archetype archetype, int chunk)
    {
        ref List<long>? stamps = ref CollectionsMarshal.GetValueRefOrAddDefault(_written, archetype, out _);
        stamps ??= [];
        if (stamps.Count <= chunk)
            CollectionsMarshal.SetCount(stamps, chunk + 1);

        stamps[chunk] = _version;
    }

    private ArchEntity GetAlive(Entity entity)
    {
        ArchEntity arch = Unsafe.BitCast<Entity, ArchEntity>(entity);
        if (!_world.IsAlive(arch))
            throw new InvalidOperationException($"{entity} is not alive.");

        return arch;
    }

    private void ThrowIfNotWorldThread()
    {
        if (_threads.IsCurrent(EngineThread.Game))
            return;

        throw new InvalidOperationException(
            "The entity world is the game thread's: hand it what another thread built as data."
        );
    }

    // Throws if the caller cannot change which components an entity has.
    // Only the world's thread can change them, and never while a loop is open.
    private void ThrowIfCannotChange()
    {
        ThrowIfNotWorldThread();
        if (_openLoops == 0)
            return;

        throw new InvalidOperationException(
            "An entity's components cannot change during a query's loop: fill a list of your own and apply it after."
        );
    }

    // The query over every entity, described once, and how a chunk is cut down to its entities.
    private static class All
    {
        internal static readonly QueryDescription Description = new();

        internal static EcsChunk Cut(Chunk chunk) => new(GetEntities(chunk));
    }

    // The query over the entities with a T1, described once, and how a chunk is cut down to
    // those components.
    private static class All<T1>
        where T1 : unmanaged, IComponent
    {
        internal static readonly QueryDescription Description = new QueryDescription().WithAll<T1>();

        internal static EcsChunk<T1> Cut(Chunk chunk, long written) =>
            new(GetEntities(chunk), GetColumn<T1>(chunk), written);

        internal static EcsMutableChunk<T1> CutMutable(Chunk chunk) => new(GetEntities(chunk), GetColumn<T1>(chunk));
    }

    // All<T1> with both components.
    private static class All<T1, T2>
        where T1 : unmanaged, IComponent
        where T2 : unmanaged, IComponent
    {
        internal static readonly QueryDescription Description = new QueryDescription().WithAll<T1, T2>();

        internal static EcsChunk<T1, T2> Cut(Chunk chunk, long written) =>
            new(GetEntities(chunk), GetColumn<T1>(chunk), GetColumn<T2>(chunk), written);

        internal static EcsMutableChunk<T1, T2> CutMutable(Chunk chunk) =>
            new(GetEntities(chunk), GetColumn<T1>(chunk), GetColumn<T2>(chunk));
    }

    // The chunks are gathered as a loop starts and stay current, because nothing can move an entity until it ends. Each
    // query uses its one walk again, so a loop allocates nothing, but a loop inside a loop over it gets its own walk.
    private sealed class Walk<TChunk>(Ecs ecs, QueryDescription description, Func<Chunk, long, TChunk> cut)
        : IEnumerable<TChunk>,
            IEnumerator<TChunk>
        where TChunk : allows ref struct
    {
        private readonly List<Chunk> _chunks = [];
        private readonly List<long> _written = [];
        private int _index;
        private bool _isWalking;

        public TChunk Current => cut(_chunks[_index], _written[_index]);

        object IEnumerator.Current =>
            throw new NotSupportedException("A chunk is spans over storage, which cannot be boxed.");

        public void Dispose()
        {
            _isWalking = false;
            ecs._openLoops--;
        }

        public IEnumerator<TChunk> GetEnumerator()
        {
            Walk<TChunk> walk = _isWalking ? new Walk<TChunk>(ecs, description, cut) : this;
            walk.Start();

            return walk;
        }

        public bool MoveNext() => ++_index < _chunks.Count;

        public void Reset() =>
            throw new NotSupportedException("A walk runs once per loop: start another loop to walk again.");

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        private void Start()
        {
            _chunks.Clear();
            _written.Clear();
            foreach (Archetype archetype in ecs._world.Query(in description).GetArchetypeIterator())
            {
                for (int index = 0; index < archetype.ChunkCount; index++)
                {
                    _chunks.Add(archetype.GetChunk(index));
                    _written.Add(ecs.GetWritten(archetype, index));
                }
            }

            _index = -1;
            _isWalking = true;
            ecs._openLoops++;
        }
    }

    // The entities of one bulk create that have the same components.
    private sealed class Group(ArchComponentType[] types, Type[] clrTypes)
    {
        public ArchComponentType[] Types { get; } = types;

        public Type[] ClrTypes { get; } = clrTypes;

        // The indexes of the entities in the call's input.
        public List<int> Members { get; } = [];

        public bool Matches(ImmutableArray<IComponent> components)
        {
            if (components.Length != ClrTypes.Length)
                return false;

            for (int i = 0; i < ClrTypes.Length; i++)
            {
                if (components[i].GetType() != ClrTypes[i])
                    return false;
            }

            return true;
        }
    }

    // The typed work on a component that the ECS holds only as IComponent. The type argument comes from the component's
    // declaration, because a published game cannot make a generic type at run time.
    private abstract class Column(ArchComponentType type)
    {
        public ArchComponentType Type { get; } = type;

        public static Column Create(ComponentType declared) => declared.Visit(new Maker());

        public abstract void Write(Array column, int index, IComponent value);

        private sealed class Maker : IComponentVisitor<Column>
        {
            public Column Visit<T>()
                where T : unmanaged, IComponent
            {
                // Arch makes a chunk's arrays by the component type. A published game cannot make one by reflection.
                ArrayRegistry.Add<T>();

                return new Typed<T>();
            }
        }

        private sealed class Typed<T>() : Column(Component<T>.ComponentType)
            where T : unmanaged, IComponent
        {
            public override void Write(Array column, int index, IComponent value) =>
                Unsafe.As<T[]>(column)[index] = (T)value;
        }
    }
}
