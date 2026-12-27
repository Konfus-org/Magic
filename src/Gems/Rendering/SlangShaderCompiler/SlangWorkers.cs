using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using Magic.Debugging;
using Magic.Utils;

namespace Magic.SlangShaderCompiler;

/// <summary>
/// The workers that compile at the same time (a pool): it runs each compile and each reflection on a
/// <see cref="SlangWorker"/> of its own, and stops the workers when no work came for a while.
/// </summary>
/// <remarks>
/// Any thread.
/// </remarks>
internal sealed class SlangWorkers : Disposable
{
    // How long the workers stay started once nothing asks them for anything: long enough to bridge the gaps between a
    // cold load's compiles.
    private static readonly TimeSpan _idleTime = TimeSpan.FromSeconds(10);

    // How many compiles and reflections run at the same time, each on its own SlangWorker.
    private readonly int _workerCount;

    // One slot for each worker that can run: work holds one while it uses a worker.
    private readonly SemaphoreSlim _slots;

    // The workers that no work uses now. Work that finds none makes one, which its slot in _slots
    // allows.
    private readonly ConcurrentStack<SlangWorker> _free = new();

    // The seconds of each phase of a shader's load, tagged with the phase: compile, reflect or lock_wait.
    private readonly Histogram<double> _loadDuration;

    // The run's App.Lifetime, which ends before the gem is disposed, so work that still waits for its
    // turn gives up.
    private readonly CancellationToken _lifetime;

    private readonly TimeProvider _time;

    // Releases the workers _idleTime after the last work. Each piece of work starts it again, as a
    // debounce.
    private readonly ITimer _idle;

    // Held while the timer releases the workers. The timer can still call after it is disposed, so the stop takes the
    // lock to wait for a release that runs, and _isStopped ends each later one.
    private readonly Lock _release = new();

    private bool _isStopped;

    public SlangWorkers(int workerCount, Metrics metrics, TimeProvider time, CancellationToken lifetime)
    {
        _workerCount = workerCount;
        _slots = new SemaphoreSlim(_workerCount, _workerCount);
        // Tracked in creation order, so on disposal the stop below runs first, then the slots, then the meter.
        Meter meter = Track(metrics.CreateMeter("Magic.Gems.SlangShaderCompiler"));
        Track(_slots);
        _lifetime = lifetime;
        _time = time;
        _loadDuration = meter.CreateHistogram<double>(
            "magic.gems.slang_shader_compiler.load.duration",
            "s",
            "One phase of a shader's load."
        );
        _idle = time.CreateTimer(_ => ReleaseWhenIdle(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);

        // The work already running finishes, then the timer stops and a release that it began ends, before the workers
        // are freed. Waiting for them is safe: the frame loop has ended, and neither needs an engine thread.
        Track(() =>
        {
            for (int i = 0; i < _workerCount; i++)
            {
                _slots.Wait();
            }

            _idle.Dispose();
            lock (_release)
            {
                _isStopped = true;
            }

            ReleaseFree();
        });
    }

    /// <summary>
    /// How many workers a machine with <paramref name="processorCount"/> threads gets: at most half of them, and at most
    /// <paramref name="maxWorkers"/>, but never less than one.
    /// </summary>
    public static int GetWorkerCount(int processorCount, int maxWorkers) =>
        Math.Clamp(processorCount / 2, 1, Math.Max(maxWorkers, 1));

    /// <summary>
    /// Runs <paramref name="work"/> on the thread of a free worker, when a slot is free.
    /// </summary>
    /// <remarks>
    /// It records the wait for the slot, and the work under <paramref name="phase"/>. Work that comes after the gem is
    /// disposed ends canceled, and so does work that still waits for its turn.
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
                    long waitStart = _loadDuration.Start(_time);
                    await _slots.WaitAsync(waiting.Token).ConfigureAwait(false);
                    _loadDuration.RecordSince(
                        waitStart,
                        _time,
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
                    long workStart = _loadDuration.Start(_time);
                    if (!_free.TryPop(out worker))
                        worker = new SlangWorker();

                    Result<T> result = await worker.RunAsync(work).ConfigureAwait(false);
                    _loadDuration.RecordSince(
                        workStart,
                        _time,
                        new KeyValuePair<string, object?>(Metrics.PhaseTag, phase)
                    );

                    return result;
                }
                finally
                {
                    if (worker is not null)
                        _free.Push(worker);
                    _idle.Change(_idleTime, Timeout.InfiniteTimeSpan);
                    _slots.Release();
                }
            },
            cancel
        );

    // Releases the workers when every slot is free. Work that holds a slot starts the timer again as it ends.
    private void ReleaseWhenIdle()
    {
        lock (_release)
        {
            if (_isStopped)
                return;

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
    }

    // Stops the free workers and gives their memory back. The next work starts one again.
    // Call it only while holding every slot of _slots.
    private void ReleaseFree()
    {
        while (_free.TryPop(out SlangWorker? worker))
        {
            worker.Dispose();
        }
    }
}
