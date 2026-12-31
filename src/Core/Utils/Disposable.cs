using System.Diagnostics.CodeAnalysis;

namespace Magic.Utils;

/// <summary>
/// Base for a class that owns resources.
/// </summary>
/// <remarks>
/// It disposes what the class tracks, last tracked first, one time. Call <see cref="Track{T}(T)"/> or
/// <see cref="Track(Action)"/> where the class makes or gets what it owns. Override <see cref="OnDispose"/> only for
/// cleanup that tracking cannot express, such as a wait or a teardown in a fixed order.
/// </remarks>
[SuppressMessage(
    "Design",
    "CA1063:Implement IDisposable Correctly",
    Justification = "No class in Magic has a finalizer, so Dispose(bool) has no false case. OnDispose replaces it."
)]
public abstract class Disposable : IDisposable
{
    // What the class tracked, in the order that it made them.
    private readonly List<IDisposable> _tracked = [];

    // 1 after the first Dispose: an int, as Interlocked takes no bool.
    private int _isDisposed;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _isDisposed, 1) == 1)
            return;

        OnDispose();
        for (int i = _tracked.Count - 1; i >= 0; i--)
        {
            _tracked[i].Dispose();
        }

        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Runs one time, on the first <see cref="Dispose"/>, before the tracked resources are disposed.
    /// </summary>
    protected virtual void OnDispose() { }

    /// <summary>
    /// Disposes <paramref name="disposable"/> with this instance, and returns it.
    /// </summary>
    /// <exception cref="ObjectDisposedException">
    /// If this instance is already disposed. Then it disposes <paramref name="disposable"/> first.
    /// </exception>
    protected T Track<T>(T disposable)
        where T : IDisposable
    {
        if (Volatile.Read(ref _isDisposed) == 1)
        {
            disposable.Dispose();

            throw new ObjectDisposedException(GetType().Name);
        }

        _tracked.Add(disposable);

        return disposable;
    }

    /// <summary>
    /// Runs <paramref name="cleanup"/> when this instance is disposed.
    /// </summary>
    protected void Track(Action cleanup) => Track(new Subscription(cleanup));
}
