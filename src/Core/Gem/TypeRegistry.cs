using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Linq;
using Magic.Utils;

namespace Magic.Gem;

// The types of one kind that Core and the gems declared, such as the component types or the script types, each until
// its gem ends. A file finds a type by its name. An error calls one of them what, such as "component type".
//
// A name that two gems registered is an error when it is asked for, and the error names both gems. It is replaced
// whole on the game thread, and read whole on any thread.
internal sealed class TypeRegistry<T>(string what)
    where T : class
{
    private Index _index = Index.Create([]);

    // In the order of the names.
    public ImmutableArray<T> All => Volatile.Read(ref _index).All;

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

    // Game thread. The subscription is disposed when the gem ends.
    public Subscription Register(string gem, IEnumerable<(string Name, T Value)> added)
    {
        ImmutableArray<Entry> entries = [.. added.Select(one => new Entry(one.Name, one.Value, gem))];
        if (entries.IsEmpty)
            return Subscription.None;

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
