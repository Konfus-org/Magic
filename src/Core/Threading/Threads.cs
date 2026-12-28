using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Threading.Channels;
using Magic.Debugging;
using Magic.Utils;

namespace Magic.Threading;

/// <summary>
/// The engine's threads, as places that an awaited flow can step onto: <c>await threads.Enter(EngineThread.Game)</c>.
/// </summary>
/// <remarks>
/// The flow goes on there when that thread next pumps. Use it for a flow whose steps must run there, such as an awaited
/// pipeline. It makes and ends the engine's threads, except the platform thread (<see cref="Start"/>). Any thread,
/// except where a member says otherwise.
/// </remarks>
public sealed class Threads
{
    // By EngineThread: the ID of each thread, and what was posted to it.
    private readonly int[] _threadIds;

    private readonly Channel<Action>[] _posted;

    // By EngineThread: what waits for the next pump of the thread.
    private readonly ConcurrentQueue<Action>[] _next;

    // By EngineThread: the thread that Start made for it, until its subscription ends.
    private readonly Thread?[] _running;

    private readonly Log _log;

    // Runs on the process's first thread. That thread is the platform thread, and each engine thread until one starts.
    internal Threads(Log log)
    {
        _log = log;
        Thread.CurrentThread.Name ??= nameof(EngineThread.Platform);
        int count = Enum.GetValues<EngineThread>().Length;
        _threadIds = new int[count];
        Array.Fill(_threadIds, Environment.CurrentManagedThreadId);
        _running = new Thread?[count];
        _posted = new Channel<Action>[count];
        _next = new ConcurrentQueue<Action>[count];
        for (int i = 0; i < count; i++)
        {
            _next[i] = new ConcurrentQueue<Action>();
            _posted[i] = Channel.CreateUnbounded<Action>(new UnboundedChannelOptions { SingleReader = true });
        }
    }

    public bool IsCurrent(EngineThread thread) =>
        Environment.CurrentManagedThreadId == Volatile.Read(ref _threadIds[(int)thread]);

    /// <summary>
    /// Throws when the calling thread is not <paramref name="thread"/>, for a member that only that thread can call.
    /// </summary>
    public void ThrowIfNotOn(EngineThread thread)
    {
        if (!IsCurrent(thread))
            throw new InvalidOperationException($"Only the {thread} thread can make this call.");
    }

    /// <summary>
    /// What to await to go on on <paramref name="thread"/>; nothing to wait for when already on it.
    /// </summary>
    public ThreadEntry Enter(EngineThread thread) => new(this, thread);

    /// <summary>
    /// What to await to go on on <paramref name="thread"/> the next time that it pumps, also when already on it.
    /// </summary>
    /// <remarks>
    /// The game thread pumps one time each frame, so a flow that awaits it again and again takes one frame each time.
    /// </remarks>
    public ThreadEntry EnterNext(EngineThread thread) => new(this, thread, IsNext: true);

    // Runs the work on the thread when it next pumps.
    internal void Post(EngineThread thread, Action work) => _posted[(int)thread].Writer.TryWrite(work);

    // Runs the work on the thread in a pump that starts after this call.
    internal void PostNext(EngineThread thread, Action work) => _next[(int)thread].Enqueue(work);

    // Makes a new thread that runs the loop. The loop pumps and runs its frames for as long as IsRunning holds: the end
    // of the subscription takes that away.
    internal Subscription Start(EngineThread thread, Action loop)
    {
        Thread made = new(() => loop()) { Name = thread.ToString(), IsBackground = true };
        Volatile.Write(ref _threadIds[(int)thread], made.ManagedThreadId);
        Volatile.Write(ref _running[(int)thread], made);
        made.Start();

        return new Subscription(() => Stop(thread));
    }

    // Whether the calling thread is still the one that Start made for the thread.
    internal bool IsRunning(EngineThread thread) => Volatile.Read(ref _running[(int)thread]) == Thread.CurrentThread;

    // Call it on that thread. Work that throws is logged, and the rest still runs.
    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "Whatever is posted is logged if it throws; one failure mustn't stop the thread."
    )]
    internal void Pump(EngineThread thread)
    {
        // Only what waited before this pump: what that work makes wait runs in the next pump.
        ConcurrentQueue<Action> next = _next[(int)thread];
        for (int left = next.Count; left > 0 && next.TryDequeue(out Action? waiting); left--)
        {
            Run(waiting);
        }

        while (_posted[(int)thread].Reader.TryRead(out Action? work))
        {
            Run(work);
        }

        void Run(Action work)
        {
            try
            {
                work();
            }
            catch (Exception ex)
            {
                _log.Error($"What was posted to the {thread} thread threw: {ex}");
            }
        }
    }

    // Waits until the thread ends its frame and stops. Then the calling thread is that thread, for what ends after it.
    private void Stop(EngineThread thread)
    {
        Thread running =
            Interlocked.Exchange(ref _running[(int)thread], null)
            ?? throw new InvalidOperationException($"The {thread} thread was already stopped.");

        // A wait at a boundary: once joined, the thread has ended and holds nothing up.
        running.Join();
        Volatile.Write(ref _threadIds[(int)thread], Environment.CurrentManagedThreadId);
    }
}
