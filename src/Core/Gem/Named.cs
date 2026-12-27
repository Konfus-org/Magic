using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Linq;
using Magic.Utils;

namespace Magic.Gem;

/// <summary>
/// What Core and the gems registered by name, such as the component types or the script types, each until its gem ends.
/// </summary>
/// <remarks>
/// A name that two gems registered is an error when it is asked for, and the error names both gems. It is replaced
/// whole on the game thread, and read whole on any thread.
/// </remarks>
/// <param name="what">What one of them is called in an error, such as <c>component type</c>.</param>
internal sealed class Named<T>(string what)
    where T : class
{
    private Index _index = Index.Create([]);

    /// <summary>
    /// Each one that is registered now, in the order of the names.
    /// </summary>
    public ImmutableArray<T> All => Volatile.Read(ref _index).All;

    /// <summary>
    /// The one named <paramref name="name"/>, or why there is not exactly one.
    /// </summary>
    public Result<T> Find(string name)
    {
        ImmutableArray<Entry> named = Volatile.Read(ref _index).ByName.GetValueOrDefault(name, []);

        return named.Length switch
        {
            1 => Result.Success(named[0].Value),
            0 => Result.Failure($"no gem that the project lists declares the {what} {name}."),
            _ => Result.Failure(
                $"more than one {what} is named {name}: they are of {string.Join(" and ", named.Select(one => one.Gem))}."
            ),
        };
    }

    /// <summary>
    /// Registers <paramref name="added"/>, each by its name, for <paramref name="gem"/>, until the subscription is
    /// disposed when the gem ends.
    /// </summary>
    /// <remarks>
    /// Call it on the game thread.
    /// </remarks>
    public Subscription Register(string gem, IEnumerable<(string Name, T Value)> added)
    {
        ImmutableArray<Entry> entries = [.. added.Select(one => new Entry(one.Name, one.Value, gem))];
        if (entries.IsEmpty)
            return new Subscription(static () => { });

        Volatile.Write(ref _index, Index.Create([.. _index.Entries, .. entries]));

        return new Subscription(() =>
            Volatile.Write(ref _index, Index.Create([.. _index.Entries.Where(one => !entries.Contains(one))]))
        );
    }

    private sealed record Entry(string Name, T Value, string Gem);

    private sealed record Index(
        ImmutableArray<Entry> Entries,
        ImmutableArray<T> All,
        FrozenDictionary<string, ImmutableArray<Entry>> ByName
    )
    {
        public static Index Create(ImmutableArray<Entry> entries) =>
            new(
                entries,
                [.. entries.OrderBy(one => one.Name, StringComparer.Ordinal).Select(one => one.Value)],
                entries
                    .GroupBy(one => one.Name, StringComparer.Ordinal)
                    .ToFrozenDictionary(group => group.Key, group => group.ToImmutableArray(), StringComparer.Ordinal)
            );
    }
}
