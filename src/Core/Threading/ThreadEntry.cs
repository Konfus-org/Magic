using System.Runtime.CompilerServices;

namespace Magic.Threading;

/// <summary>
/// What <see cref="Threads.Enter"/> and <see cref="Threads.EnterNext"/> await.
/// </summary>
/// <remarks>
/// With <paramref name="IsNext"/>, the flow waits for the next pump of the thread, also when it is on the thread.
/// </remarks>
public readonly record struct ThreadEntry(Threads Threads, EngineThread Thread, bool IsNext = false) : INotifyCompletion
{
    public bool IsCompleted => !IsNext && Threads.IsCurrent(Thread);

    public ThreadEntry GetAwaiter() => this;

    public void GetResult() { }

    public void OnCompleted(Action continuation)
    {
        if (IsNext)
            Threads.PostNext(Thread, continuation);
        else
            Threads.Post(Thread, continuation);
    }
}
