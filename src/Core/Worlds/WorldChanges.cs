using System.Collections.Concurrent;
using System.Collections.Immutable;
using Magic.Ecs;

namespace Magic.Worlds;

/// <summary>
/// What differs in one entity that a domain placed: the components it has now, and the types that it lost.
/// </summary>
/// <param name="Set">The components that the entity gained or changed, by type name.</param>
/// <param name="Removed">The type names of the components that the entity lost.</param>
public sealed record EntityChange(IReadOnlyDictionary<string, IComponent> Set, ImmutableArray<string> Removed);

/// <summary>
/// How a world differs from the entities that the files of its domains make, in memory: no JSON is made to find it or
/// to apply it.
/// </summary>
/// <remarks>
/// The entities that a domain placed are by their key. A component is the same when its type says it is equal, so a
/// type with an equality that is too strict only adds a value that did not change.
/// </remarks>
/// <param name="Changed">The placed entities that the base holds and that differ, by key.</param>
/// <param name="Added">The placed entities that the base lacks, by key, with all their components.</param>
/// <param name="Gone">The keys of the placed entities that the base holds and the world lacks.</param>
/// <param name="Made">The entities without an owner.</param>
/// <param name="IsPaused">Whether the world is paused.</param>
/// <param name="TimeScale">How fast the world runs.</param>
public sealed record WorldChanges(
    IReadOnlyDictionary<string, EntityChange> Changed,
    IReadOnlyDictionary<string, IReadOnlyDictionary<string, IComponent>> Added,
    ImmutableArray<string> Gone,
    ImmutableArray<IReadOnlyDictionary<string, IComponent>> Made,
    bool IsPaused,
    float TimeScale
)
{
    private static readonly IReadOnlyDictionary<string, IComponent> _noComponents =
        new Dictionary<string, IComponent>();

    /// <summary>
    /// How the placed entities <paramref name="now"/> differ from <paramref name="was"/>, by key, with nothing made, no
    /// pause and a time scale of 1.
    /// </summary>
    /// <remarks>
    /// Call it from any thread. It compares the entities in parallel.
    /// </remarks>
    internal static WorldChanges Between(
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, IComponent>> was,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, IComponent>> now
    )
    {
        KeyValuePair<string, IReadOnlyDictionary<string, IComponent>>[] entities = [.. now];
        EntityChange?[] changes = new EntityChange?[entities.Length];
        Parallel.ForEach(
            Partitioner.Create(0, entities.Length),
            range =>
            {
                for (int i = range.Item1; i < range.Item2; i++)
                {
                    if (was.TryGetValue(entities[i].Key, out IReadOnlyDictionary<string, IComponent>? before))
                        changes[i] = Compare(before, entities[i].Value);
                }
            }
        );

        Dictionary<string, EntityChange> changed = [];
        Dictionary<string, IReadOnlyDictionary<string, IComponent>> added = [];
        for (int i = 0; i < entities.Length; i++)
        {
            if (changes[i] is { } change)
                changed.Add(entities[i].Key, change);
            else if (!was.ContainsKey(entities[i].Key))
                added.Add(entities[i].Key, entities[i].Value);
        }

        ImmutableArray<string>.Builder gone = ImmutableArray.CreateBuilder<string>();
        foreach (string key in was.Keys)
        {
            if (!now.ContainsKey(key))
                gone.Add(key);
        }

        return new WorldChanges(changed, added, gone.ToImmutable(), [], IsPaused: false, TimeScale: 1);
    }

    /// <summary>
    /// The entities that the <paramref name="placed"/> entities make with these changes made on them: the placed first,
    /// then the added, then the made.
    /// </summary>
    /// <remarks>
    /// A change to an entity or a component that <paramref name="placed"/> does not hold, because its files no longer
    /// make it, is skipped. Safe from any thread.
    /// </remarks>
    internal ImmutableArray<ImmutableArray<IComponent>> ApplyTo(
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, IComponent>> placed
    )
    {
        HashSet<string> gone = [.. Gone];
        ImmutableArray<ImmutableArray<IComponent>>.Builder entities = ImmutableArray.CreateBuilder<
            ImmutableArray<IComponent>
        >();
        foreach ((string key, IReadOnlyDictionary<string, IComponent> components) in placed)
        {
            if (gone.Contains(key))
                continue;

            entities.Add(
                Changed.TryGetValue(key, out EntityChange? change) ? Apply(components, change) : [.. components.Values]
            );
        }

        foreach (IReadOnlyDictionary<string, IComponent> components in Added.Values)
        {
            entities.Add([.. components.Values]);
        }

        foreach (IReadOnlyDictionary<string, IComponent> components in Made)
        {
            entities.Add([.. components.Values]);
        }

        return entities.ToImmutable();
    }

    private static EntityChange? Compare(
        IReadOnlyDictionary<string, IComponent> was,
        IReadOnlyDictionary<string, IComponent> now
    )
    {
        Dictionary<string, IComponent>? set = null;
        foreach ((string type, IComponent component) in now)
        {
            if (!was.TryGetValue(type, out IComponent? before) || !before.Equals(component))
                (set ??= [])[type] = component;
        }

        ImmutableArray<string>.Builder? removed = null;
        foreach (string type in was.Keys)
        {
            if (!now.ContainsKey(type))
                (removed ??= ImmutableArray.CreateBuilder<string>()).Add(type);
        }

        return set is null && removed is null
            ? null
            : new EntityChange(set ?? _noComponents, removed?.ToImmutable() ?? []);
    }

    private static ImmutableArray<IComponent> Apply(
        IReadOnlyDictionary<string, IComponent> components,
        EntityChange change
    )
    {
        ImmutableArray<IComponent>.Builder result = ImmutableArray.CreateBuilder<IComponent>(
            components.Count + change.Set.Count
        );
        foreach ((string type, IComponent component) in components)
        {
            if (!change.Removed.Contains(type) && !change.Set.ContainsKey(type))
                result.Add(component);
        }

        foreach (IComponent component in change.Set.Values)
        {
            result.Add(component);
        }

        return result.ToImmutable();
    }
}
