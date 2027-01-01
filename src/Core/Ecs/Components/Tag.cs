using Magic.Resources.Components;

namespace Magic.Ecs.Components;

/// <summary>
/// A label with no data: a hash of its name, so a compare costs nothing and a file can name a tag no code declares.
/// </summary>
/// <remarks>
/// <see cref="Create"/> makes one from a name, the same on each run and machine. <see cref="TagNames"/> has the
/// names of the run. An entity holds its tags in a <see cref="Tags"/>.
/// </remarks>
public readonly record struct Tag(int Id)
{
    public static Tag None => default;

    /// <summary>
    /// Where a domain's player goes.
    /// </summary>
    public static Tag Spawn { get; } = Create("spawn");

    /// <summary>
    /// The player.
    /// </summary>
    public static Tag Player { get; } = Create("player");

    /// <summary>
    /// Outlives every domain that replaces the world.
    /// </summary>
    public static Tag Global { get; } = Create("global");

    /// <summary>
    /// Never moves: what a gem may bake its world position into, such as the split of a large mesh into the tiles of
    /// its domain.
    /// </summary>
    public static Tag Static { get; } = Create("static");

    public bool IsValid => Id != 0;

    /// <summary>
    /// Returns the tag named <paramref name="name"/>.
    /// </summary>
    /// <remarks>
    /// It is FNV-1a, the hash of Fowler, Noll and Vo in its 32-bit form, over the UTF-16 code units of the name. A name
    /// that hashes to 0, <see cref="None"/>, gets 1. Source: RFC 9923, "The FNV Non-Cryptographic Hash Algorithm", 2026
    /// (https://www.rfc-editor.org/rfc/rfc9923.html), which hashes bytes.
    /// </remarks>
    public static Tag Create(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);

        uint hash = 2166136261u;
        foreach (char character in name)
        {
            hash ^= character;
            hash = unchecked(hash * 16777619u);
        }

        int id = unchecked((int)hash);

        return new Tag(id == 0 ? 1 : id);
    }
}
