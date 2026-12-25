using System.Collections.Concurrent;

namespace Magic.Utils;

/// <summary>
/// Gives each distinct value one ID, from 1 up, and gives the value of an ID back.
/// </summary>
/// <remarks>
/// 0 is no value. Use it from any thread. A struct can then hold the ID in place of the value, and stay plain unmanaged
/// data.
/// </remarks>
internal sealed class ValueIds<T>
    where T : notnull
{
    private readonly ConcurrentDictionary<T, int> _ids = [];

    private readonly ConcurrentDictionary<int, T> _values = [];

    // Held while an ID is added, so that two threads that add the same value get the same ID.
    private readonly Lock _adding = new();

    private int _last;

    /// <summary>
    /// The ID of <paramref name="value"/>, which the first ask of the value adds.
    /// </summary>
    public int GetId(T value)
    {
        if (_ids.TryGetValue(value, out int id))
            return id;

        lock (_adding)
        {
            if (_ids.TryGetValue(value, out id))
                return id;

            id = ++_last;
            _values[id] = value;
            _ids[value] = id;

            return id;
        }
    }

    /// <summary>
    /// The value of <paramref name="id"/>, which <see cref="GetId"/> gave.
    /// </summary>
    public T Get(int id) => _values[id];
}
