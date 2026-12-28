using System.Linq;
using Magic.Utils;

namespace Magic.Gem;

/// <summary>
/// What Core and the gems provide, by type, for a gem's parts to take (<see cref="GemDescription.Provides{T}"/>).
/// </summary>
/// <remarks>
/// A part is made when it is first asked for, so the parts are made in the order of what they take. Game thread.
/// </remarks>
public sealed class Services
{
    private readonly Dictionary<Type, Entry> _entries = [];

    internal Services() { }

    /// <summary>
    /// The <typeparamref name="T"/> that Core or a gem provides.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// If nothing provides it, if it was not made, or if it needs the part that asks for it.
    /// </exception>
    public T Get<T>()
        where T : class =>
        Find<T>()
        ?? throw new InvalidOperationException(
            $"it needs {FormatName(typeof(T))}, which no gem that the project lists provides."
        );

    /// <summary>
    /// The <typeparamref name="T"/> that Core or a gem provides, or null when nothing provides it.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// If it was not made, or if it needs the part that asks for it.
    /// </exception>
    public T? Find<T>()
        where T : class => (T?)Find(typeof(T));

    // As C# writes it: IAssetImporter<Texture>, not IAssetImporter`1.
    internal static string FormatName(Type type)
    {
        if (!type.IsGenericType)
            return type.Name;

        string name = type.Name[..type.Name.IndexOf('`', StringComparison.Ordinal)];

        return $"{name}<{string.Join(", ", Array.ConvertAll(type.GetGenericArguments(), FormatName))}>";
    }

    /// <summary>
    /// What provides <paramref name="type"/>, or null when nothing does.
    /// </summary>
    /// <remarks>
    /// For code that has only a type, such as the stored settings of a gem.
    /// </remarks>
    internal object? Find(Type type)
    {
        if (!_entries.TryGetValue(type, out Entry? entry))
            return null;

        if (entry.Value is { } value)
            return value;

        if (entry.Create is null || entry.IsMaking)
            throw new InvalidOperationException($"it needs {FormatName(type)}, which needs it: a cycle.");

        entry.IsMaking = true;
        try
        {
            entry.Value = entry.Create(this);
        }
        finally
        {
            entry.IsMaking = false;
        }

        return entry.Value;
    }

    // What outlives a run, which the host adds before the parts of the run.
    internal void Add<T>(T value)
        where T : class => _entries.Add(typeof(T), new Entry("Core") { Value = value });

    // A part or the settings of Core or of a gem, made at the first ask.
    internal void Add(Type type, string owner, Func<Services, object> create) =>
        _entries.Add(type, new Entry(owner) { Create = create });

    // Each service that is added from now on leaves when the subscription is disposed: the parts of one run.
    internal Subscription StartRun()
    {
        HashSet<Type> lasting = [.. _entries.Keys];

        return new Subscription(() =>
        {
            foreach (Type type in _entries.Keys.Where(type => !lasting.Contains(type)).ToArray())
            {
                _entries.Remove(type);
            }
        });
    }

    // Who provides type: Core, or a gem by its name. Null when nothing does.
    internal string? FindOwner(Type type) => _entries.GetValueOrDefault(type)?.Owner;

    private sealed class Entry(string owner)
    {
        public string Owner => owner;

        public object? Value { get; set; }

        public Func<Services, object>? Create { get; init; }

        public bool IsMaking { get; set; }
    }
}
