using System.Collections.Concurrent;
using System.Numerics;
using Magic.Projects;
using Magic.Utils;

namespace Magic.Events;

/// <summary>
/// Carries messages between gems, with one queue for each message type.
/// </summary>
/// <remarks>
/// Any thread can publish a message. Each gem reads it in the next frame from <see cref="Frame.Events"/> in a hook, in
/// load order, until a gem handles it. A message is a struct. After the buffers for its type have grown, publish and
/// read do not allocate.
/// </remarks>
public sealed class EventCoordinator
{
    private readonly ConcurrentDictionary<Type, IEventQueue> _queues = new();
    private readonly Lock _adding = new();

    // The queues as an array, replaced when a queue is added, so that a take does not allocate.
    private IEventQueue[] _all = [];

    /// <summary>
    /// Gives <paramref name="message"/> to every gem in the next frame.
    /// </summary>
    public void Publish<T>(in T message)
        where T : struct, IEvent => GetQueue<T>().Published.Enqueue(message);

    /// <summary>
    /// Calls <paramref name="subscriber"/> when each <typeparamref name="T"/> is taken for a frame, until the
    /// subscription is disposed.
    /// </summary>
    public Subscription Subscribe<T>(Action<T> subscriber)
        where T : struct, IEvent => GetQueue<T>().Subscribe(subscriber);

    // Call it only from the frame loop, one time each frame, before the frame starts.
    internal FrameEvents Take()
    {
        foreach (IEventQueue queue in Volatile.Read(ref _all))
        {
            queue.Take();
            queue.Dispatch();
        }

        return new FrameEvents(this);
    }

    // Call it only on the game thread.
    internal Span<T> GetTaken<T>()
        where T : struct, IEvent =>
        _queues.TryGetValue(typeof(T), out IEventQueue? queue) ? ((EventQueue<T>)queue).GetUnhandled() : [];

    private EventQueue<T> GetQueue<T>()
        where T : struct, IEvent
    {
        if (_queues.TryGetValue(typeof(T), out IEventQueue? found))
            return (EventQueue<T>)found;

        lock (_adding)
        {
            if (_queues.TryGetValue(typeof(T), out found))
                return (EventQueue<T>)found;

            EventQueue<T> added = new();
            _queues[typeof(T)] = added;
            Volatile.Write(ref _all, [.. _all, added]);

            return added;
        }
    }

    // Erases the message type of a queue, so that a take can go through all queues.
    private interface IEventQueue
    {
        void Take();

        void Dispatch();
    }

    private sealed class EventQueue<T> : IEventQueue
        where T : struct, IEvent
    {
        // Each take reuses this array and grows it when needed.
        private T[] _taken = [];

        private int _takenCount;

        private Action<T>? _subscribers;

        public ConcurrentQueue<T> Published { get; } = new();

        public Subscription Subscribe(Action<T> subscriber)
        {
            ArgumentNullException.ThrowIfNull(subscriber);
            Action<T>? current;
            Action<T>? updated;
            do
            {
                current = Volatile.Read(ref _subscribers);
                updated = (Action<T>?)Delegate.Combine(current, subscriber);
            } while (Interlocked.CompareExchange(ref _subscribers, updated, current) != current);

            return new Subscription(() => Remove(subscriber));
        }

        // Removes the handled messages, so that a reader does not get a message that an earlier reader handled.
        public Span<T> GetUnhandled()
        {
            int kept = 0;
            for (int i = 0; i < _takenCount; i++)
            {
                if (!_taken[i].IsHandled)
                    _taken[kept++] = _taken[i];
            }

            _takenCount = kept;

            return _taken.AsSpan(0, _takenCount);
        }

        public void Take()
        {
            // Take only the messages published before the take began. A message published during the take waits for the
            // next take.
            int count = Published.Count;
            if (_taken.Length < count)
                Array.Resize(ref _taken, (int)BitOperations.RoundUpToPowerOf2((uint)count));

            _takenCount = 0;
            while (_takenCount < count && Published.TryDequeue(out T message))
            {
                _taken[_takenCount++] = message;
            }
        }

        public void Dispatch()
        {
            Action<T>? subscribers = Volatile.Read(ref _subscribers);
            if (subscribers is null)
                return;

            for (int i = 0; i < _takenCount; i++)
            {
                subscribers(_taken[i]);
            }
        }

        private void Remove(Action<T> subscriber)
        {
            Action<T>? current;
            Action<T>? updated;
            do
            {
                current = Volatile.Read(ref _subscribers);
                updated = (Action<T>?)Delegate.Remove(current, subscriber);
            } while (Interlocked.CompareExchange(ref _subscribers, updated, current) != current);
        }
    }
}
