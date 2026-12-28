using System.Collections;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Linq;

namespace Magic.Media;

/// <summary>
/// The params of a <see cref="Material"/>, by the names of its shader's members:
/// <c>material.Params["roughness"] = 0.8f</c>.
/// </summary>
/// <remarks>
/// Set params only on the game thread; you can set them while the asset is in use. Read them from any thread. Each
/// change replaces the whole snapshot of values, so a reader on another thread never sees a half-made change. Each
/// change also adds one to <see cref="Version"/>, which a reader compares with the count it last read. Setting a param
/// to the value it has counts nothing. As JSON, it is an object of params by name, <c>{ "roughness": { "x": 0.8 }
/// }</c>. The params keep the order in which they were added, so a material that is read and written again has them in
/// the order of its file. A param that is set again keeps its place.
/// </remarks>
public sealed class MaterialParamDictionary
    : IDictionary<string, MaterialParam>,
        IReadOnlyDictionary<string, MaterialParam>
{
    // A list, not an ImmutableDictionary, whose order comes from the hashes of the names, which differ in each process.
    // A material has few params, so a search of the list is short.
    private ImmutableArray<KeyValuePair<string, MaterialParam>> _values = [];

    private long _version;

    public int Count => _values.Length;

    public bool IsReadOnly => false;

    public ICollection<string> Keys => [.. _values.Select(static param => param.Key)];

    public ICollection<MaterialParam> Values => [.. _values.Select(static param => param.Value)];

    /// <summary>
    /// How many times it has changed.
    /// </summary>
    /// <remarks>
    /// Read it before the values. A change counts only after its values are in, so the values that you read after it
    /// are at least as new as it says.
    /// </remarks>
    public long Version => Volatile.Read(ref _version);

    IEnumerable<string> IReadOnlyDictionary<string, MaterialParam>.Keys => Keys;

    IEnumerable<MaterialParam> IReadOnlyDictionary<string, MaterialParam>.Values => Values;

    public MaterialParam this[string key]
    {
        get =>
            TryGetValue(key, out MaterialParam? value)
                ? value
                : throw new KeyNotFoundException($"The material sets no param named {key}.");
        set
        {
            if (value is null)
                throw new ArgumentNullException(nameof(value), $"The param {key} is null.");

            int index = FindIndex(_values, key);
            if (index < 0)
                Change(_values.Add(KeyValuePair.Create(key, value)));
            else if (_values[index].Value != value)
                Change(_values.SetItem(index, KeyValuePair.Create(key, value)));
        }
    }

    public void Add(KeyValuePair<string, MaterialParam> item) => Add(item.Key, item.Value);

    public void Add(string key, MaterialParam value)
    {
        if (ContainsKey(key))
            throw new ArgumentException($"The material already sets a param named {key}.", nameof(key));

        this[key] = value;
    }

    public void Clear()
    {
        if (!_values.IsEmpty)
            Change([]);
    }

    public bool Contains(KeyValuePair<string, MaterialParam> item) => _values.Contains(item);

    public bool ContainsKey(string key) => FindIndex(_values, key) >= 0;

    public void CopyTo(KeyValuePair<string, MaterialParam>[] array, int arrayIndex) =>
        _values.CopyTo(array, arrayIndex);

    /// <summary>
    /// Its params as they are now, a snapshot nothing changes as it is walked.
    /// </summary>
    public IEnumerator<KeyValuePair<string, MaterialParam>> GetEnumerator() =>
        ((IEnumerable<KeyValuePair<string, MaterialParam>>)_values).GetEnumerator();

    public bool Remove(KeyValuePair<string, MaterialParam> item) => Contains(item) && Remove(item.Key);

    public bool Remove(string key)
    {
        int index = FindIndex(_values, key);
        if (index < 0)
            return false;

        Change(_values.RemoveAt(index));

        return true;
    }

    public bool TryGetValue(string key, [MaybeNullWhen(false)] out MaterialParam value)
    {
        // One snapshot for the search and the read: the game thread can change the params between them.
        ImmutableArray<KeyValuePair<string, MaterialParam>> values = _values;
        int index = FindIndex(values, key);
        value = index < 0 ? null : values[index].Value;

        return index >= 0;
    }

    // The place of the param named key in values, or -1.
    private static int FindIndex(ImmutableArray<KeyValuePair<string, MaterialParam>> values, string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        for (int i = 0; i < values.Length; i++)
        {
            if (string.Equals(values[i].Key, key, StringComparison.Ordinal))
                return i;
        }

        return -1;
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    // Takes values in place of the snapshot, then counts the change.
    // Only the game thread calls it, so it is enough to write the count after the values.
    private void Change(ImmutableArray<KeyValuePair<string, MaterialParam>> values)
    {
        _values = values;
        Volatile.Write(ref _version, _version + 1);
    }
}
