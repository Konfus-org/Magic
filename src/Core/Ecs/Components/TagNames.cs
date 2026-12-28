using System.Collections.Concurrent;

namespace Magic.Ecs.Components;

/// <summary>
/// The names of the tags of the run, as a <see cref="Tag"/> is only the hash of its name.
/// </summary>
/// <remarks>
/// <para>
/// What reads a name from a file, or tags an entity in code, makes the tag here, so that an export and
/// <c>query domain</c> can write its name. <see cref="Tag.Create"/> gives the same tag, for a comparison that needs no
/// name.
/// </para>
/// <para>
/// A tag that only a saved world holds has no name. Any thread.
/// </para>
/// </remarks>
public sealed class TagNames
{
    private readonly ConcurrentDictionary<int, string> _names = [];

    // Core's own tags, such as Tag.Spawn, are known from the start.
    internal TagNames()
    {
        Add("spawn");
        Add("player");
        Add("global");
        Add("static");
    }

    /// <summary>
    /// Keeps <paramref name="name"/>, and gives the tag that it names.
    /// </summary>
    public Tag Add(string name)
    {
        Tag tag = Tag.Create(name);
        _names[tag.Id] = name;

        return tag;
    }

    /// <summary>
    /// The name that <paramref name="tag"/> was made from, or null when no name of this run hashes to it.
    /// </summary>
    public string? Find(Tag tag) => _names.GetValueOrDefault(tag.Id);
}
