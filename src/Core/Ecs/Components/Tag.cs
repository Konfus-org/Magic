using System.Collections.Concurrent;

namespace Magic.Ecs.Components;

/// <summary>
/// A label with no data: a hash of its name, so a compare costs nothing and a file can name a tag no code declares.
/// </summary>
/// <remarks>
/// <see cref="From"/> makes one from a name, the same on each run and machine. An entity holds its tags in a
/// <see cref="Tags"/>.
/// </remarks>
public readonly record struct Tag(int Id)
{
    // The name of each tag that From made in this run, by its id. The tag itself stays a hash, so an
    // entity's tags keep their size.
    // Every tag of a prefab and of a command goes through From, so the names of the world are here. A
    // tag that only a saved world holds has no name. It holds ids and text alone, so the code of a gem unloads with
    // its names still here.
    private static readonly ConcurrentDictionary<int, string> _names = [];

    public static Tag None => default;

    /// <summary>
    /// Where a domain's player goes.
    /// </summary>
    public static Tag Spawn { get; } = From("spawn");

    /// <summary>
    /// The player.
    /// </summary>
    public static Tag Player { get; } = From("player");

    /// <summary>
    /// Outlives every domain that replaces the world.
    /// </summary>
    public static Tag Global { get; } = From("global");

    /// <summary>
    /// Never moves: what a gem may bake its world position into, such as the split of a large mesh into the tiles of
    /// its domain.
    /// </summary>
    public static Tag Static { get; } = From("static");

    public bool IsValid => Id != 0;

    /// <summary>
    /// Returns the tag named <paramref name="name"/>.
    /// </summary>
    /// <remarks>
    /// It is FNV-1a, the hash of Fowler, Noll and Vo in its 32-bit form, over the UTF-16 code units of the name. A name
    /// that hashes to 0, <see cref="None"/>, gets 1. Source: RFC 9923, "The FNV Non-Cryptographic Hash Algorithm", 2026
    /// (https://www.rfc-editor.org/rfc/rfc9923.html), which hashes bytes.
    /// </remarks>
    public static Tag From(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);

        uint hash = 2166136261u;
        foreach (char character in name)
        {
            hash ^= character;
            hash = unchecked(hash * 16777619u);
        }

        int id = unchecked((int)hash);
        id = id == 0 ? 1 : id;
        _names[id] = name;

        return new Tag(id);
    }

    /// <summary>
    /// The name that this tag was made from, or null when no name of this run hashes to it.
    /// </summary>
    public string? GetName() => _names.GetValueOrDefault(Id);
}
