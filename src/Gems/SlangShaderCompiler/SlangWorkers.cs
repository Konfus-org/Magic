using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using Magic.Debugging;
using Magic.Utils;

namespace Magic.SlangShaderCompiler;

/// <summary>
/// The compilers that run at the same time (a pool): it runs each compile and each reflection on a
/// <see cref="SlangWorker"/> of its own, and stops the workers when no work came for a while.
/// </summary>
/// <remarks>
/// Any thread.
/// </remarks>
internal sealed class SlangWorkers : Disposable
{
    /// <summary>
    /// How long the compiler stays started once nothing asks it for anything: long enough to bridge the gaps between a
    /// cold load's compiles.
    /// </summary>
    private const int IdleMs = 10_000;

    /// <summary>
    /// How many compiles and reflections run at the same time, each on its own <see cref="SlangWorker"/>.
    /// </summary>
    /// <remarks>
    /// Each worker holds a global session of a few hundred megabytes, so the pool stays small.
    /// </remarks>
    // PROTO: the cap of 4 is a guess, to tune from a measured cold load.
    private static readonly int _workerCount = Math.Clamp(Environment.ProcessorCount / 2, 1, 4);

    /// <summary>
    /// One slot for each worker that can run: work holds one while it uses a worker.
    /// </summary>
    private readonly SemaphoreSlim _slots = new(_workerCount, _workerCount);

    /// <summary>
    /// The workers that no work uses now. Work that finds none makes one, which its slot in <see cref="_slots"/>
    /// allows.
    /// </summary>
    private readonly ConcurrentStack<SlangWorker> _free = new();

    private readonly Meter _meter = new("Magic.Gems.SlangShaderCompiler");

    /// <summary>
    /// The seconds of each phase of a shader's load, tagged with the phase: compile, reflect or lock_wait.
    /// </summary>
    private readonly Histogram<double> _loadDuration;

    /// <summary>
    /// The run's <see cref="App.Lifetime"/>, which ends before the gem is disposed, so work that still waits for its
    /// turn gives up.
    /// </summary>
    private readonly CancellationToken _lifetime;

    /// <summary>
    /// Releases the workers <see cref="IdleMs"/> after the last work. Each piece of work starts it again, as a
    /// debounce.
    /// </summary>
    private readonly Timer _idle;

    public SlangWorkers(CancellationToken lifetime)
    {
        // Tracked in creation order, so on disposal the stop below runs first, then the slots, then the meter.
        Track(_meter);
        Track(_slots);
        _lifetime = lifetime;
        _loadDuration = _meter.CreateHistogram<double>(
            "magic.gems.slang_shader_compiler.load.duration",
            "s",
            "One phase of a shader's load."
        );
        _idle = new Timer(_ => ReleaseWhenIdle());

        // The work already running finishes, then the timer stops, a release it began finishing, before the workers
        // are freed. Waiting for them is safe: the frame loop has ended, and neither needs an engine thread.
        Track(() =>
        {
            for (int i = 0; i < _workerCount; i++)
            {
                _slots.Wait();
            }

            using (ManualResetEvent stopped = new(false))
            {
                _idle.Dispose(stopped);
                stopped.WaitOne();
            }

            ReleaseFree();
        });
    }

    /// <summary>
    /// Runs <paramref name="work"/> on a free worker, on a thread of the pool, when a slot is free. It records the
    /// wait for the slot, and the work under <paramref name="phase"/>.
    /// </summary>
    /// <remarks>
    /// Work that comes after the gem is disposed ends cancelled, and so does work that still waits for its turn.
    /// </remarks>
    public Task<Result<T>> RunAsync<T>(Func<SlangWorker, Result<T>> work, string phase, CancellationToken cancel) =>
        Task.Run(
            async () =>
            {
                try
                {
                    using CancellationTokenSource waiting = CancellationTokenSource.CreateLinkedTokenSource(
                        cancel,
                        _lifetime
                    );
                    long waitStart = _loadDuration.Start();
                    await _slots.WaitAsync(waiting.Token).ConfigureAwait(false);
                    _loadDuration.RecordSince(
                        waitStart,
                        new KeyValuePair<string, object?>(Metrics.PhaseTag, "lock_wait")
                    );
                }
                catch (ObjectDisposedException) when (_lifetime.IsCancellationRequested)
                {
                    throw new OperationCanceledException("The shader compiler is disposed.");
                }

                SlangWorker? worker = null;
                try
                {
                    long workStart = _loadDuration.Start();
                    if (!_free.TryPop(out worker) && !SlangWorker.TryCreate(out worker))
                        return Result.Failure("the Slang compiler could not start.");

                    Result<T> result = work(worker);
                    _loadDuration.RecordSince(workStart, new KeyValuePair<string, object?>(Metrics.PhaseTag, phase));

                    return result;
                }
                finally
                {
                    if (worker is not null)
                        _free.Push(worker);
                    _idle.Change(IdleMs, Timeout.Infinite);
                    _slots.Release();
                }
            },
            cancel
        );

    /// <summary>
    /// Releases the workers when every slot is free. Work that holds a slot starts the timer again as it ends.
    /// </summary>
    private void ReleaseWhenIdle()
    {
        int taken = 0;
        while (taken < _workerCount && _slots.Wait(0))
        {
            taken++;
        }

        if (taken == _workerCount)
            ReleaseFree();
        if (taken > 0)
            _slots.Release(taken);
    }

    /// <summary>
    /// Stops the free workers and gives their memory back. The next work starts one again.
    /// </summary>
    /// <remarks>
    /// Call it only while holding every slot of <see cref="_slots"/>.
    /// </remarks>
    private void ReleaseFree()
    {
        while (_free.TryPop(out SlangWorker? worker))
        {
            worker.Dispose();
        }
    }
}
