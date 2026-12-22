namespace Magic.Projects;

/// <summary>
/// What Core and the gems provide, by type, for a gem's <see cref="GemBuilder.EntryPoint{T}"/> to take.
/// </summary>
/// <remarks>
/// A gem's part is reached when it is first asked for. The gem that provides it is made then, before the gem that asks,
/// so the gems are made in the order of what they take. Game thread.
/// </remarks>
public sealed class Services
{
    private readonly Dictionary<Type, Entry> _entries = [];

    internal Services() { }

    /// <summary>
    /// The <typeparamref name="T"/> that Core or a gem provides.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// If nothing provides it, if its gem was not made, or if it needs the gem that asks for it.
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
    /// If its gem was not made, or if it needs the gem that asks for it.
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

        // The gem's own settings are made while it is made; its parts are reached only once it is.
        entry.MakeOwner?.Invoke();
        if (entry.Value is { } made)
            return made;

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

    internal void Add<T>(T value)
        where T : class => _entries.Add(typeof(T), new Entry("Core") { Value = value });

    // Made at its first ask.
    internal void Add<T>(Func<Services, T> create)
        where T : class => _entries.Add(typeof(T), new Entry("Core") { Create = create });

    // A gem's entry: makeOwner makes the gem, and create, when given, makes the value once the gem is being made.
    internal void Add(Type type, string owner, Action makeOwner, Func<Services, object>? create) =>
        _entries.Add(type, new Entry(owner) { MakeOwner = makeOwner, Create = create });

    // Who provides type: Core, or a gem by its name. Null when nothing does.
    internal string? FindOwner(Type type) => _entries.GetValueOrDefault(type)?.Owner;

    // A gem's part, set when the gem is made.
    internal void Set(Type type, object value) => _entries[type].Value = value;

    private sealed class Entry(string owner)
    {
        public string Owner => owner;

        public object? Value { get; set; }

        public Func<Services, object>? Create { get; init; }

        public Action? MakeOwner { get; init; }

        public bool IsMaking { get; set; }
    }
}
