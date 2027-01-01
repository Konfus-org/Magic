namespace Magic.Graphics.Graph;

// A list that the render graph fills each frame and empties after it, which hands out parts of itself as memory
// with no copy.
// It is a pool for one frame: its array stays from frame to frame, so a steady frame allocates nothing. A part given
// out holds until the next frame writes over it. When the list grows, a part given out before keeps the old array, so
// it holds too.
internal sealed class FrameList<T>
{
    private T[] _items = new T[64];

    public int Count { get; private set; }

    // Every item added since the last Clear.
    public ReadOnlyMemory<T> Memory => new(_items, 0, Count);

    public void Add(in T item) => Append(1)[0] = item;

    // Adds count items, and gives them to write.
    public Span<T> Append(int count)
    {
        if (Count + count > _items.Length)
        {
            T[] grown = new T[Math.Max(_items.Length * 2, Count + count)];
            _items.AsSpan(0, Count).CopyTo(grown);
            _items = grown;
        }

        Span<T> added = _items.AsSpan(Count, count);
        Count += count;

        return added;
    }

    // The items from start to the end.
    public ReadOnlyMemory<T> GetFrom(int start) => new(_items, start, Count - start);

    // Takes off the items from start to the end.
    public void RemoveFrom(int start) => Count = start;

    public void Clear() => Count = 0;
}
