using System.Linq;

namespace Magic.VulkanGraphics.Heap;

// Holds resources of one kind by their heap ids, at most capacity; id 0 is never taken.
// The id of a removed resource stays taken until it is released, because the frames in flight can still name it. The
// type that makes the resources of a kind derives from it.
internal class Slots<T>(uint capacity)
{
    private readonly List<T?> _items = [default];
    private readonly Stack<uint> _free = new();

    // Every resource held.
    protected IEnumerable<T> Items => _items.OfType<T>();

    public T? this[uint id] => id < _items.Count ? _items[(int)id] : default;

    public bool TryAdd(T item, out uint id)
    {
        if (_free.TryPop(out id))
        {
            _items[(int)id] = item;

            return true;
        }

        if (_items.Count >= capacity)
            return false;

        id = (uint)_items.Count;
        _items.Add(item);

        return true;
    }

    // Takes the resource out and hands it back, its id still taken; null when there is none.
    public T? Remove(uint id)
    {
        T? item = this[id];
        if (item is not null)
            _items[(int)id] = default;

        return item;
    }

    // Puts item under the taken id, in place of the resource there.
    public void Replace(uint id, T item) => _items[(int)id] = item;

    // Lets a removed resource's id be taken again.
    protected void Release(uint id) => _free.Push(id);
}
