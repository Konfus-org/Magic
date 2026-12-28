using System.Collections.Concurrent;

namespace Magic.Threading;

/// <summary>
/// Gives one reader thread the newest value that one writer thread fills, and neither thread waits.
/// </summary>
/// <remarks>
/// The writer fills <see cref="Back"/> and publishes it. The reader takes the newest published value and returns it
/// when done with it. A value published and not yet taken becomes the next back, so the newest wins. Values are reused,
/// as in a pool, so fill each value whole. Use one writer and one reader.
/// </remarks>
public sealed class Mailbox<T>
    where T : class, new()
{
    private readonly ConcurrentQueue<T> _returned = new();

    private T? _published;

    // What TakeNewest took last: the reader's until a newer one is taken.
    private T? _taken;

    /// <summary>
    /// The value the writer fills next, holding whatever it held last time.
    /// </summary>
    /// <remarks>
    /// Only the writer's thread uses it.
    /// </remarks>
    public T Back { get; private set; } = new();

    /// <summary>
    /// Gives <see cref="Back"/> to the reader.
    /// </summary>
    /// <remarks>
    /// Call it on the writer's thread. It replaces a value that the reader has not taken, and that value becomes the
    /// next back. Else the next back is a returned value or a new one.
    /// </remarks>
    public void Publish() =>
        Back = Interlocked.Exchange(ref _published, Back) ?? (_returned.TryDequeue(out T? value) ? value : new T());

    /// <summary>
    /// The newest published value, or the one taken before when none is newer; null until one is published.
    /// </summary>
    /// <remarks>
    /// Call it on the reader's thread. The value that it replaces goes back to the writer to fill again.
    /// </remarks>
    public T? TakeNewest()
    {
        if (Interlocked.Exchange(ref _published, null) is not { } newest)
            return _taken;

        if (_taken is not null)
            _returned.Enqueue(_taken);

        _taken = newest;

        return _taken;
    }
}
