using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Linq;
using Magic.Media;
using Magic.Utils;

namespace Magic.Ecs;

/// <summary>
/// The component types that Core and the gems of the run declare, found by the id that a file gives.
/// </summary>
/// <remarks>
/// A published game cannot search its code, so Core and each gem name their components in their registration. The id
/// of a component is the id of its <see cref="Component"/> asset. Each is kept while its gem runs. Registered on the
/// game thread. Read on any thread.
/// </remarks>
public sealed class ComponentTypes
{
    // Replaced whole on the game thread, and read whole on any thread.
    private Index _index = Index.Create([]);

    internal ComponentTypes() { }

    /// <summary>
    /// Each component type, in the order of the names.
    /// </summary>
    public ImmutableArray<ComponentType> All => Volatile.Read(ref _index).All;

    /// <summary>
    /// Finds the component type that a file names with <paramref name="id"/>, or says why there is none.
    /// </summary>
    public Result<ComponentType> Find(ulong id) =>
        Volatile.Read(ref _index).ById.TryGetValue(id, out ComponentType? found)
            ? Result.Success(found)
            : Result.Failure($"no gem that the project lists declares a component type with the id {id}.");

    /// <summary>
    /// Finds the component type of the struct <paramref name="type"/>, or says why there is none.
    /// </summary>
    public Result<ComponentType> Find(Type type) =>
        Volatile.Read(ref _index).All.FirstOrDefault(declared => declared.Type == type) is { } found
            ? Result.Success(found)
            : Result.Failure($"no gem that the project lists declares the component type {type.Name}.");

    /// <summary>
    /// Finds the id that a file names the struct <paramref name="type"/> with, or says why there is none.
    /// </summary>
    public Result<ulong> FindId(Type type) =>
        Volatile.Read(ref _index).Ids.TryGetValue(type, out ulong id)
            ? Result.Success(id)
            : Result.Failure(
                $"the component type {type.Name} has no {type.Name}.cs with a .meta, so no file names it."
            );

    /// <summary>
    /// Adds the component types that a gem declares, each with the id of its asset or with null when it has none,
    /// until the subscription is disposed when the gem ends.
    /// </summary>
    /// <remarks>
    /// Call it on the game thread.
    /// </remarks>
    internal Subscription Register(IEnumerable<(ComponentType Type, ulong? Id)> types)
    {
        ImmutableArray<(ComponentType Type, ulong? Id)> added = [.. types];
        if (added.IsEmpty)
            return Subscription.None;

        Volatile.Write(ref _index, Index.Create([.. _index.Entries, .. added]));

        return new Subscription(() =>
            Volatile.Write(ref _index, Index.Create([.. _index.Entries.Where(one => !added.Contains(one))]))
        );
    }

    private sealed record Index(
        ImmutableArray<(ComponentType Type, ulong? Id)> Entries,
        ImmutableArray<ComponentType> All,
        FrozenDictionary<ulong, ComponentType> ById,
        FrozenDictionary<Type, ulong> Ids
    )
    {
        public static Index Create(ImmutableArray<(ComponentType Type, ulong? Id)> entries) =>
            new(
                entries,
                [.. entries.Select(static one => one.Type).OrderBy(static type => type.Name, StringComparer.Ordinal)],
                entries
                    .Where(static one => one.Id is not null)
                    .ToFrozenDictionary(static one => one.Id.GetValueOrDefault(), static one => one.Type),
                entries
                    .Where(static one => one.Id is not null)
                    .ToFrozenDictionary(static one => one.Type.Type, static one => one.Id.GetValueOrDefault())
            );
    }
}
