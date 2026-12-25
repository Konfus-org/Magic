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
    private int _disposed; // 0 = active, 1 = disposed

    private List<IDisposable>? _disposables;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        OnDispose();
        if (_disposables is not null)
        {
            for (int i = _disposables.Count - 1; i >= 0; i--)
            {
                _disposables[i].Dispose();
            }

            _disposables = null;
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
        if (Volatile.Read(ref _disposed) == 1)
        {
            disposable.Dispose();

            throw new ObjectDisposedException(GetType().Name);
        }

        _disposables ??= [];
        _disposables.Add(disposable);

        return disposable;
    }

    /// <summary>
    /// Runs <paramref name="disposeAction"/> when this instance is disposed.
    /// </summary>
    protected void Track(Action disposeAction) => Track(new Subscription(disposeAction));
}
