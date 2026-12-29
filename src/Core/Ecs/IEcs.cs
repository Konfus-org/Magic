using System.Collections;
using System.Collections.Immutable;
using Magic.Debugging;

namespace Magic.Ecs;

/// <summary>
/// The entity world: the entities and the components that they have.
/// </summary>
/// <remarks>
/// <para>
/// A component is an unmanaged struct that implements <see cref="IComponent"/>. The ECS stores components in columns,
/// not in managed objects.
/// </para>
/// <para>
/// Work over many entities is a system: a function over chunks, the entities stored together, which a gem calls from
/// its own hook through <see cref="Query()"/>.
/// </para>
/// <para>
/// A call reads or writes. <see cref="Query{T1}()"/> and <see cref="Get{T}"/> read, through read-only spans and
/// references. <see cref="Mutate{T1}()"/>, <see cref="Mutate{T}(Entity)"/>, <see cref="Set{T}"/> and the calls that
/// change which components an entity has write. They mark each chunk that they give out or change as written, also
/// when nothing is written. A reader that keeps the <see cref="EcsQuery{TChunk}.Version"/> of its query knows that a
/// chunk whose <see cref="EcsChunk{T1}.Written"/> is not higher did not change since.
/// </para>
/// <para>
/// Make each call on the thread that made the gem that gives the world, or the call throws. Work on another thread
/// gives what it made to that thread as data.
/// </para>
/// <para>
/// A change to which components an entity has (<see cref="Create(ReadOnlySpan{IComponent})"/>, <see cref="Destroy"/>,
/// <see cref="Remove{T}"/>, or <see cref="Set{T}"/> of a component it does not have) moves it between columns. Such a
/// change throws during the loop of a query, so make it after the loop. Each call but <see cref="IsAlive"/> and
/// <see cref="Has{T}"/> throws for an entity that is not alive.
/// </para>
/// </remarks>
public interface IEcs
{
    /// <summary>
    /// Creates an entity with <paramref name="components"/>, one of each type.
    /// </summary>
    /// <remarks>
    /// Use it for components that are known only at run time, such as from a file or a save. It boxes.
    /// </remarks>
    Entity Create(ReadOnlySpan<IComponent> components);

    /// <summary>
    /// Creates one entity for each of <paramref name="entities"/>, its components, and writes them to
    /// <paramref name="created"/> in the same order.
    /// </summary>
    /// <remarks>
    /// <see cref="Create(ReadOnlySpan{IComponent})"/> for many entities at once: it groups them by their components
    /// and creates each group in one step. Use it to load a domain or a save.
    /// </remarks>
    void CreateMany(ReadOnlySpan<ImmutableArray<IComponent>> entities, Span<Entity> created);

    /// <summary>
    /// Destroys each of <paramref name="entities"/> that is alive, as <see cref="Destroy"/> does.
    /// </summary>
    void DestroyMany(ReadOnlySpan<Entity> entities);

    /// <summary>
    /// Destroys the entity and its components.
    /// </summary>
    /// <remarks>
    /// A later entity gets its slot, with a new <see cref="Entity.Version"/>.
    /// </remarks>
    void Destroy(Entity entity);

    bool IsAlive(Entity entity);

    /// <summary>
    /// Copies of every component the entity has, boxed.
    /// </summary>
    IComponent[] GetComponents(Entity entity);

    /// <summary>
    /// Gives the entity <paramref name="component"/>, or overwrites the one it has.
    /// </summary>
    void Set<T>(Entity entity, in T component)
        where T : unmanaged, IComponent;

    /// <summary>
    /// Gives the entity each of <paramref name="components"/>, one of each type, or overwrites the one it has.
    /// </summary>
    /// <remarks>
    /// It boxes.
    /// </remarks>
    void Set(Entity entity, ReadOnlySpan<IComponent> components);

    /// <summary>
    /// Returns a reference to the component of the entity, to read.
    /// </summary>
    /// <remarks>
    /// The reference is good until the components of the entity change. It throws when the entity has no such
    /// component.
    /// </remarks>
    ref readonly T Get<T>(Entity entity)
        where T : unmanaged, IComponent;

    /// <summary>
    /// <see cref="Get{T}"/> to write: a write goes straight into storage, and the entity's chunk is marked written.
    /// </summary>
    ref T Mutate<T>(Entity entity)
        where T : unmanaged, IComponent;

    bool Has<T>(Entity entity)
        where T : unmanaged, IComponent;

    /// <summary>
    /// Takes the component off the entity; nothing happens when it has none.
    /// </summary>
    void Remove<T>(Entity entity)
        where T : unmanaged, IComponent;

    /// <summary>
    /// Every entity, chunk by chunk, on this thread.
    /// </summary>
    /// <remarks>
    /// It allocates nothing.
    /// </remarks>
    EcsQuery<EcsChunk> Query();

    /// <summary>
    /// The entities that have a <typeparamref name="T1"/>, chunk by chunk, on this thread, with read-only spans
    /// straight over storage.
    /// </summary>
    EcsQuery<EcsChunk<T1>> Query<T1>()
        where T1 : unmanaged, IComponent;

    /// <summary>
    /// <see cref="Query{T1}"/> over the entities that have both components.
    /// </summary>
    EcsQuery<EcsChunk<T1, T2>> Query<T1, T2>()
        where T1 : unmanaged, IComponent
        where T2 : unmanaged, IComponent;

    /// <summary>
    /// <see cref="Query{T1}()"/> to write: writing through the spans changes the components, and every chunk the loop
    /// walks is marked written.
    /// </summary>
    EcsQuery<EcsMutableChunk<T1>> Mutate<T1>()
        where T1 : unmanaged, IComponent;

    /// <summary>
    /// <see cref="Mutate{T1}()"/> over the entities that have both components.
    /// </summary>
    EcsQuery<EcsMutableChunk<T1, T2>> Mutate<T1, T2>()
        where T1 : unmanaged, IComponent
        where T2 : unmanaged, IComponent;

    /// <summary>
    /// Runs <paramref name="run"/> over the chunks of <see cref="Mutate{T1}()"/> on the worker threads, one chunk per
    /// thread at a time, and returns once every chunk is done.
    /// </summary>
    /// <remarks>
    /// Each chunk is marked written. Call it from the thread of the world. A chunk goes to one thread alone, so
    /// <paramref name="run"/> writes only through the chunk it gets: it must not touch the world, another chunk or
    /// state that another chunk's thread writes.
    /// </remarks>
    /// <param name="state">What <paramref name="run"/> needs, the same for every chunk.</param>
    /// <param name="run">What to do with one chunk.</param>
    void MutateParallel<TState, T1>(in TState state, EcsChunkRun<TState, EcsMutableChunk<T1>> run)
        where T1 : unmanaged, IComponent;

    /// <summary>
    /// <see cref="MutateParallel{TState, T1}"/> over the entities that have both components.
    /// </summary>
    void MutateParallel<TState, T1, T2>(in TState state, EcsChunkRun<TState, EcsMutableChunk<T1, T2>> run)
        where T1 : unmanaged, IComponent
        where T2 : unmanaged, IComponent;
}

// For a run with no gem that provides the ECS: it holds no entities, so each query is empty and each change does
// nothing.
internal sealed class NoEcs(Log log) : IEcs
{
    private readonly Log _log = log;

    private bool _hasWarned;

    public Entity Create(ReadOnlySpan<IComponent> components)
    {
        Warn();

        return default;
    }

    public void CreateMany(ReadOnlySpan<ImmutableArray<IComponent>> entities, Span<Entity> created)
    {
        Warn();
        created.Clear();
    }

    public void DestroyMany(ReadOnlySpan<Entity> entities) { }

    public void Destroy(Entity entity) { }

    public bool IsAlive(Entity entity) => false;

    public IComponent[] GetComponents(Entity entity) => [];

    public void Set<T>(Entity entity, in T component)
        where T : unmanaged, IComponent { }

    public void Set(Entity entity, ReadOnlySpan<IComponent> components) { }

    public ref readonly T Get<T>(Entity entity)
        where T : unmanaged, IComponent => throw new InvalidOperationException(NotAlive(entity));

    public ref T Mutate<T>(Entity entity)
        where T : unmanaged, IComponent => throw new InvalidOperationException(NotAlive(entity));

    public bool Has<T>(Entity entity)
        where T : unmanaged, IComponent => false;

    public void Remove<T>(Entity entity)
        where T : unmanaged, IComponent { }

    public EcsQuery<EcsChunk> Query() => None<EcsChunk>();

    public EcsQuery<EcsChunk<T1>> Query<T1>()
        where T1 : unmanaged, IComponent => None<EcsChunk<T1>>();

    public EcsQuery<EcsChunk<T1, T2>> Query<T1, T2>()
        where T1 : unmanaged, IComponent
        where T2 : unmanaged, IComponent => None<EcsChunk<T1, T2>>();

    public EcsQuery<EcsMutableChunk<T1>> Mutate<T1>()
        where T1 : unmanaged, IComponent => None<EcsMutableChunk<T1>>();

    public EcsQuery<EcsMutableChunk<T1, T2>> Mutate<T1, T2>()
        where T1 : unmanaged, IComponent
        where T2 : unmanaged, IComponent => None<EcsMutableChunk<T1, T2>>();

    public void MutateParallel<TState, T1>(in TState state, EcsChunkRun<TState, EcsMutableChunk<T1>> run)
        where T1 : unmanaged, IComponent { }

    public void MutateParallel<TState, T1, T2>(in TState state, EcsChunkRun<TState, EcsMutableChunk<T1, T2>> run)
        where T1 : unmanaged, IComponent
        where T2 : unmanaged, IComponent { }

    private static string NotAlive(Entity entity) => $"The entity {entity.Id} is not alive: no gem provides the ECS.";

    private static EcsQuery<TChunk> None<TChunk>()
        where TChunk : allows ref struct => new(new NoChunks<TChunk>(), 0);

    // One time, at the first entity that is lost, so that a run that makes no entity logs nothing.
    private void Warn()
    {
        if (_hasWarned)
            return;

        _hasWarned = true;
        _log.Warn("No gem that the project lists provides the ECS (IEcs), so the world holds no entities.");
    }

    // A chunk is a ref struct, which no array or list holds, so the empty walk is a type of its own.
    private sealed class NoChunks<TChunk> : IEnumerable<TChunk>
        where TChunk : allows ref struct
    {
        public IEnumerator<TChunk> GetEnumerator() => new End();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        private sealed class End : IEnumerator<TChunk>
        {
            public TChunk Current => throw new InvalidOperationException("A walk of no chunks has no current chunk.");

            object IEnumerator.Current =>
                throw new InvalidOperationException("A walk of no chunks has no current chunk.");

            public void Dispose() { }

            public bool MoveNext() => false;

            public void Reset() { }
        }
    }
}
