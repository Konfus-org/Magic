namespace Magic.Graphics.Resources;

/// <summary>
/// Gives out ranges of a pool, such as the indices of the meshes in one buffer, and takes them back.
/// </summary>
/// <remarks>
/// A free list with first fit: a new range is the first free range that is large enough, else the end of the pool. A
/// range that is given back joins the free ranges beside it, and the pool ends earlier when its last range is free.
/// Nothing moves a range that is in use, so what holds an offset into the pool keeps it. Not thread-safe.
/// </remarks>
public sealed class RangeAllocator
{
    // The free ranges below the end, by their start. No two touch.
    private readonly List<(int First, int Count)> _free = [];

    /// <summary>
    /// The end of the last range that is in use: the size that the pool needs.
    /// </summary>
    public int End { get; private set; }

    /// <summary>
    /// The sum of the ranges that are in use.
    /// </summary>
    public int UsedCount { get; private set; }

    /// <summary>
    /// Gets the start of a range of <paramref name="count"/> that nothing else has.
    /// </summary>
    public int Allocate(int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        UsedCount += count;
        for (int i = 0; i < _free.Count; i++)
        {
            (int first, int free) = _free[i];
            if (free < count)
                continue;

            if (free == count)
                _free.RemoveAt(i);
            else
                _free[i] = (first + count, free - count);

            return first;
        }

        int end = End;
        End += count;

        return end;
    }

    /// <summary>
    /// Gives back the range of <paramref name="count"/> at <paramref name="first"/>, which
    /// <see cref="Allocate"/> gave out.
    /// </summary>
    public void Free(int first, int count)
    {
        if (count == 0)
            return;

        UsedCount -= count;
        int at = 0;
        while (at < _free.Count && _free[at].First < first)
        {
            at++;
        }

        // The range joins the free range after it, then the one before it.
        _free.Insert(at, (first, count));
        if (at + 1 < _free.Count && first + count == _free[at + 1].First)
        {
            _free[at] = (first, count + _free[at + 1].Count);
            _free.RemoveAt(at + 1);
        }

        if (at > 0 && _free[at - 1].First + _free[at - 1].Count == first)
        {
            _free[at - 1] = (_free[at - 1].First, _free[at - 1].Count + _free[at].Count);
            _free.RemoveAt(at);
        }

        // A free range at the end is not kept: the pool ends where it starts.
        (int lastFirst, int lastCount) = _free[^1];
        if (lastFirst + lastCount != End)
            return;

        End = lastFirst;
        _free.RemoveAt(_free.Count - 1);
    }
}
