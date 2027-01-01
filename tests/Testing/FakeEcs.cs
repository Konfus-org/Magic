using System.Collections;
using System.Collections.Immutable;
using System.Linq;
using Magic.Ecs;
using Magic.Gem;
using Magic.Threading;

namespace Magic.Testing;

/// <summary>
/// An entity world in memory, with each entity in a chunk of its own.
/// </summary>
/// <remarks>
/// It keeps no static state, so the tests that use it run at the same time. As <see cref="IEcs"/> says, it throws for a
/// dead entity, for a call from another thread, and for a change of the components of an entity during a loop. Its ids
/// start at 1 and go up in the order that the entities are created, and no later entity gets the id of a dead one.
/// A parallel run stays on the game thread, so a test of what a worker thread may not do needs the real world.
/// </remarks>
public sealed class FakeEcs(Threads threads, ComponentTypes componentTypes) : IEcs
{
    // In the order that they were created, which is the order of a query.
    private readonly List<Row> _rows = [];

    // How many loops of queries are open.
    private int _openLoops;

    private int _lastId;

    // A write stamps its row with it. Each read query moves it on, so that what is written after one is newer.
    private long _version = 1;

    /// <summary>
    /// A gem that provides the world.
    /// </summary>
    public static void Register(GemRegistration gem) =>
        gem.Provides<IEcs>(static services => new FakeEcs(services.Get<Threads>(), services.Get<ComponentTypes>()));

    public Entity Create(ReadOnlySpan<IComponent> components)
    {
        ThrowIfCannotChange();
        Row row = new(new Entity(++_lastId, 0, 1));
        foreach (IComponent component in components)
        {
            Write(row, component);
        }

        row.Written = _version;
        _rows.Add(row);

        return row.Entity;
    }

    public void CreateMany(ReadOnlySpan<ImmutableArray<IComponent>> entities, Span<Entity> created)
    {
        for (int i = 0; i < entities.Length; i++)
        {
            created[i] = Create(entities[i].AsSpan());
        }
    }

    public void DestroyMany(ReadOnlySpan<Entity> entities)
    {
        ThrowIfCannotChange();
        foreach (Entity entity in entities)
        {
            _rows.RemoveAll(row => row.Entity == entity);
        }
    }

    public void Destroy(Entity entity)
    {
        ThrowIfCannotChange();
        _rows.Remove(GetAlive(entity));
    }

    public bool IsAlive(Entity entity)
    {
        ThrowIfNotOnGame();

        return _rows.Exists(row => row.Entity == entity);
    }

    public IComponent[] GetComponents(Entity entity) =>
        [.. GetAlive(entity).Columns.Select(static column => (IComponent?)column.GetValue(0)).OfType<IComponent>()];

    public void Set<T>(Entity entity, in T component)
        where T : unmanaged, IComponent
    {
        Row row = GetAlive(entity);
        if (row.Find<T>() is null)
            ThrowIfCannotChange();

        row.Set(component);
        row.Written = _version;
    }

    public void Set(Entity entity, ReadOnlySpan<IComponent> components)
    {
        Row row = GetAlive(entity);
        foreach (IComponent component in components)
        {
            Write(row, component);
        }

        row.Written = _version;
    }

    public ref readonly T Get<T>(Entity entity)
        where T : unmanaged, IComponent => ref GetColumn<T>(GetAlive(entity))[0];

    public ref T Mutate<T>(Entity entity)
        where T : unmanaged, IComponent
    {
        Row row = GetAlive(entity);
        row.Written = _version;

        return ref GetColumn<T>(row)[0];
    }

    public bool Has<T>(Entity entity)
        where T : unmanaged, IComponent => IsAlive(entity) && GetAlive(entity).Find<T>() is not null;

    public void Remove<T>(Entity entity)
        where T : unmanaged, IComponent
    {
        Row row = GetAlive(entity);
        if (row.Find<T>() is not { } column)
            return;

        ThrowIfCannotChange();
        row.Columns.Remove(column);
        row.Written = _version;
    }

    public EcsQuery<EcsChunk> Query() => new(Walk(static _ => true, static row => new EcsChunk(row.Entities)), 0);

    public EcsQuery<EcsChunk<T1>> Query<T1>()
        where T1 : unmanaged, IComponent =>
        new(Walk(Has<T1>, static row => new EcsChunk<T1>(row.Entities, GetColumn<T1>(row), row.Written)), _version++);

    public EcsQuery<EcsChunk<T1, T2>> Query<T1, T2>()
        where T1 : unmanaged, IComponent
        where T2 : unmanaged, IComponent =>
        new(
            Walk(
                Has<T1, T2>,
                static row => new EcsChunk<T1, T2>(row.Entities, GetColumn<T1>(row), GetColumn<T2>(row), row.Written)
            ),
            _version++
        );

    public EcsQuery<EcsMutableChunk<T1>> Mutate<T1>()
        where T1 : unmanaged, IComponent
    {
        Stamp(Has<T1>);

        return new(Walk(Has<T1>, static row => new EcsMutableChunk<T1>(row.Entities, GetColumn<T1>(row))), 0);
    }

    public EcsQuery<EcsMutableChunk<T1, T2>> Mutate<T1, T2>()
        where T1 : unmanaged, IComponent
        where T2 : unmanaged, IComponent
    {
        Stamp(Has<T1, T2>);

        return new(
            Walk(
                Has<T1, T2>,
                static row => new EcsMutableChunk<T1, T2>(row.Entities, GetColumn<T1>(row), GetColumn<T2>(row))
            ),
            0
        );
    }

    public void MutateParallel<TState, T1>(in TState state, EcsChunkRun<TState, EcsMutableChunk<T1>> run)
        where T1 : unmanaged, IComponent
    {
        ThrowIfLoopIsOpen();
        foreach (EcsMutableChunk<T1> chunk in Mutate<T1>())
        {
            run(in state, chunk);
        }
    }

    public void MutateParallel<TState, T1, T2>(in TState state, EcsChunkRun<TState, EcsMutableChunk<T1, T2>> run)
        where T1 : unmanaged, IComponent
        where T2 : unmanaged, IComponent
    {
        ThrowIfLoopIsOpen();
        foreach (EcsMutableChunk<T1, T2> chunk in Mutate<T1, T2>())
        {
            run(in state, chunk);
        }
    }

    private static bool Has<T1>(Row row)
        where T1 : unmanaged, IComponent => row.Find<T1>() is not null;

    private static bool Has<T1, T2>(Row row)
        where T1 : unmanaged, IComponent
        where T2 : unmanaged, IComponent => Has<T1>(row) && Has<T2>(row);

    private static T[] GetColumn<T>(Row row)
        where T : unmanaged, IComponent =>
        row.Find<T>() ?? throw new InvalidOperationException($"{row.Entity} has no {typeof(T).Name}.");

    private Chunks<TChunk> Walk<TChunk>(Predicate<Row> matches, Func<Row, TChunk> cut)
        where TChunk : allows ref struct
    {
        ThrowIfNotOnGame();

        return new Chunks<TChunk>(this, matches, cut);
    }

    private void Stamp(Predicate<Row> matches)
    {
        foreach (Row row in _rows.Where(row => matches(row)))
        {
            row.Written = _version;
        }
    }

    // Writes the component, whose type is known only at run time, into the row.
    private void Write(Row row, IComponent component)
    {
        ComponentType type =
            componentTypes.Find(component.GetType()).Value
            ?? throw new InvalidOperationException($"{component.GetType().Name} is not a declared component.");
        if (!row.Columns.Exists(column => column.GetType().GetElementType() == component.GetType()))
            ThrowIfCannotChange();

        type.Visit(new Writer(row, component));
    }

    private Row GetAlive(Entity entity)
    {
        ThrowIfNotOnGame();

        return _rows.Find(row => row.Entity == entity)
            ?? throw new InvalidOperationException($"{entity} is not alive.");
    }

    private void ThrowIfNotOnGame()
    {
        if (!threads.IsCurrent(EngineThread.Game))
            throw new InvalidOperationException("The entity world is the game thread's.");
    }

    private void ThrowIfLoopIsOpen()
    {
        ThrowIfNotOnGame();
        if (_openLoops > 0)
            throw new InvalidOperationException("A parallel run cannot start while a query's loop is open.");
    }

    private void ThrowIfCannotChange()
    {
        ThrowIfNotOnGame();
        if (_openLoops > 0)
            throw new InvalidOperationException("The components of an entity cannot change during a query's loop.");
    }

    // One entity: its components, each in an array of one, so that a query can give a span over it.
    private sealed class Row(Entity entity)
    {
        public Entity[] Entities { get; } = [entity];

        public Entity Entity => Entities[0];

        public List<Array> Columns { get; } = [];

        public long Written { get; set; }

        public T[]? Find<T>() => Columns.OfType<T[]>().FirstOrDefault();

        public void Set<T>(T component)
        {
            if (Find<T>() is { } column)
                column[0] = component;
            else
                Columns.Add(new[] { component });
        }
    }

    private sealed class Writer(Row row, IComponent component) : IComponentVisitor<bool>
    {
        public bool Visit<T>()
            where T : unmanaged, IComponent
        {
            row.Set((T)component);

            return true;
        }
    }

    // An iterator method cannot give a ref struct.
    private sealed class Chunks<TChunk>(FakeEcs ecs, Predicate<Row> matches, Func<Row, TChunk> cut)
        : IEnumerable<TChunk>
        where TChunk : allows ref struct
    {
        public IEnumerator<TChunk> GetEnumerator() => new Loop<TChunk>(ecs, ecs._rows.FindAll(matches), cut);

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed class Loop<TChunk> : IEnumerator<TChunk>
        where TChunk : allows ref struct
    {
        private readonly FakeEcs _ecs;
        private readonly List<Row> _rows;
        private readonly Func<Row, TChunk> _cut;
        private int _index = -1;

        public Loop(FakeEcs ecs, List<Row> rows, Func<Row, TChunk> cut)
        {
            _ecs = ecs;
            _rows = rows;
            _cut = cut;
            _ecs._openLoops++;
        }

        public TChunk Current => _cut(_rows[_index]);

        object IEnumerator.Current => throw new NotSupportedException();

        public void Dispose() => _ecs._openLoops--;

        public bool MoveNext() => ++_index < _rows.Count;

        public void Reset() => throw new NotSupportedException();
    }
}
