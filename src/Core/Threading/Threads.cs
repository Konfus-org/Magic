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
    /// <summary>
    /// By <see cref="EngineThread"/>: which thread it is, and what was posted to it.
    /// </summary>
    private readonly int[] _threadIds;

    private readonly Channel<Action>[] _posted;

    /// <summary>
    /// By <see cref="EngineThread"/>: the thread <see cref="Start"/> made for it, until the end of its subscription
    /// takes it away.
    /// </summary>
    private readonly Thread?[] _running;

    /// <summary>
    /// Made on the process's first thread, which it names and takes as the platform thread, and as every engine thread
    /// until one is started.
    /// </summary>
    internal Threads()
    {
        Thread.CurrentThread.Name ??= nameof(EngineThread.Platform);
        int count = Enum.GetValues<EngineThread>().Length;
        _threadIds = new int[count];
        Array.Fill(_threadIds, Environment.CurrentManagedThreadId);
        _running = new Thread?[count];
        _posted = new Channel<Action>[count];
        for (int i = 0; i < count; i++)
        {
            _posted[i] = Channel.CreateUnbounded<Action>(new UnboundedChannelOptions { SingleReader = true });
        }
    }

    public bool IsCurrent(EngineThread thread) =>
        Environment.CurrentManagedThreadId == Volatile.Read(ref _threadIds[(int)thread]);

    /// <summary>
    /// What to await to go on on <paramref name="thread"/>; nothing to wait for when already on it.
    /// </summary>
    public ThreadEntry Enter(EngineThread thread) => new(this, thread);

    /// <summary>
    /// Has <paramref name="work"/> run on <paramref name="thread"/> as it next pumps. Any thread.
    /// </summary>
    internal void Post(EngineThread thread, Action work) => _posted[(int)thread].Writer.TryWrite(work);

    /// <summary>
    /// Makes <paramref name="thread"/> a thread of its own, which runs what was posted to it, then
    /// <paramref name="frame"/>, again and again until the subscription ends. It is that thread from now on.
    /// </summary>
    /// <remarks>
    /// The end of the subscription stops the thread once its frame is done, and waits for it. From then on, the
    /// thread that ended the subscription is <paramref name="thread"/>, for what ends after it.
    /// </remarks>
    internal Subscription Start(EngineThread thread, Action frame)
    {
        // The thread's loop, for as long as it is still the one running `thread`: the end of the subscription takes
        // that away.
        Thread made = new(() =>
        {
            while (Volatile.Read(ref _running[(int)thread]) == Thread.CurrentThread)
            {
                Pump(thread);
                frame();
            }
        })
        {
            Name = thread.ToString(),
            IsBackground = true,
        };
        Volatile.Write(ref _threadIds[(int)thread], made.ManagedThreadId);
        Volatile.Write(ref _running[(int)thread], made);
        made.Start();

        return new Subscription(() => Stop(thread));
    }

    /// <summary>
    /// Runs what was posted to <paramref name="thread"/>, and the flows that stepped onto it, each until it next
    /// leaves. One that throws is logged, and the rest still run. On that thread.
    /// </summary>
    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "Whatever is posted is logged if it throws; one failure mustn't stop the thread."
    )]
    internal void Pump(EngineThread thread)
    {
        while (_posted[(int)thread].Reader.TryRead(out Action? work))
        {
            try
            {
                work();
            }
            catch (Exception ex)
            {
                Log.Error($"What was posted to the {thread} thread threw: {ex}");
            }
        }
    }

    /// <summary>
    /// Ends the thread that <see cref="Start"/> made for <paramref name="thread"/> once its frame is done, and waits
    /// for it. The calling thread is <paramref name="thread"/> from then on.
    /// </summary>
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
