using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using Magic.Debugging;
using Magic.Utils;

namespace Magic;

/// <summary>
/// The exit of the process, which waits for the critical work that is open.
/// </summary>
internal sealed class AppExit : Disposable
{
    private readonly TimeProvider _time;

    private readonly Log _log;

    private readonly CancellationTokenSource _exiting;

    // Fires at the next time limit of an open Critical, after the exit was asked for.
    private readonly ITimer _limit;

    private readonly Lock _lock = new();

    // Each open Critical, written whole. With _isAsked, under _lock.
    private ImmutableArray<Critical> _open = [];

    private bool _isAsked;

    public AppExit(TimeProvider time, Log log)
    {
        _time = time;
        _log = log;
        _exiting = Track(new CancellationTokenSource());
        _limit = Track(
            time.CreateTimer(
                _ => WaitForCriticalCompletionOrTimeout(),
                null,
                Timeout.InfiniteTimeSpan,
                Timeout.InfiniteTimeSpan
            )
        );
    }

    /// <summary>
    /// Canceled when the process exits: after <see cref="Ask"/>, once no critical work is open.
    /// </summary>
    public CancellationToken Token => _exiting.Token;

    public bool IsExiting => _exiting.IsCancellationRequested;

    /// <summary>
    /// Asks for the exit. While critical work is open, the exit waits until the last one ends or passes its time
    /// limit.
    /// </summary>
    public void Ask()
    {
        lock (_lock)
        {
            if (_open.Length > 0 && !_isAsked)
            {
                _log.Info(
                    $"Exits when {string.Join(" and ", _open.Select(critical => critical.Name))} finishes.",
                    onScreen: true
                );
            }

            _isAsked = true;
        }

        WaitForCriticalCompletionOrTimeout();
    }

    /// <summary>
    /// Critical work starts: an exit waits for it, up to its limit from now.
    /// </summary>
    public void Start(Critical critical)
    {
        critical.StartedTimestamp = _time.GetTimestamp();
        lock (_lock)
        {
            _open = _open.Add(critical);
        }

        WaitForCriticalCompletionOrTimeout();
    }

    /// <summary>
    /// Critical work ends: the exit that waits for it goes on once no other is open.
    /// </summary>
    public void End(Critical critical)
    {
        lock (_lock)
        {
            _open = _open.Remove(critical);
        }

        WaitForCriticalCompletionOrTimeout();
    }

    // After Ask: stops the wait for each open Critical past its time limit, with a warning. Then exits when none is
    // open, else looks again at the next limit.
    private void WaitForCriticalCompletionOrTimeout()
    {
        lock (_lock)
        {
            if (!_isAsked || _exiting.IsCancellationRequested)
                return;

            long now = _time.GetTimestamp();
            TimeSpan next = TimeSpan.MaxValue;
            foreach (Critical critical in _open)
            {
                TimeSpan left = critical.Limit - _time.GetElapsedTime(critical.StartedTimestamp, now);
                if (left > TimeSpan.Zero)
                {
                    next = left < next ? left : next;

                    continue;
                }

                _log.Warn(
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Exits before {critical.Name} finishes: it is open longer than {critical.Limit.TotalSeconds} s."
                    )
                );
                _open = _open.Remove(critical);
            }

            if (_open.Length > 0)
            {
                _limit.Change(next, Timeout.InfiniteTimeSpan);

                return;
            }
        }

        _exiting.Cancel();
    }
}
