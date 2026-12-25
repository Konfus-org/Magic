namespace Magic.Testing;

/// <summary>
/// A clock that stands still until the test moves it on.
/// </summary>
public sealed class FakeTime : TimeProvider
{
    private readonly Lock _lock = new();

    private readonly List<FakeTimer> _timers = [];

    private long _ticks;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp() => Volatile.Read(ref _ticks);

    public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddTicks(GetTimestamp());

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        FakeTimer timer = new(this, () => callback(state));
        timer.Change(dueTime, period);

        return timer;
    }

    /// <summary>
    /// Moves the clock on by <paramref name="time"/>, and runs each timer that is due then one time.
    /// </summary>
    public void Advance(TimeSpan time)
    {
        List<FakeTimer> due = [];
        lock (_lock)
        {
            _ticks += time.Ticks;
            foreach (FakeTimer timer in _timers)
            {
                if (timer.DueTicks <= _ticks)
                    due.Add(timer);
            }

            foreach (FakeTimer timer in due)
            {
                Schedule(timer, timer.Period);
            }
        }

        foreach (FakeTimer timer in due)
        {
            timer.Run();
        }
    }

    // An infinite wait takes the timer out. Under _lock.
    private void Schedule(FakeTimer timer, TimeSpan wait)
    {
        _timers.Remove(timer);
        if (wait == Timeout.InfiniteTimeSpan)
            return;

        timer.DueTicks = _ticks + wait.Ticks;
        _timers.Add(timer);
    }

    private sealed class FakeTimer(FakeTime time, Action run) : ITimer
    {
        public Action Run => run;

        public long DueTicks { get; set; }

        public TimeSpan Period { get; private set; }

        public void Dispose() => Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (time._lock)
            {
                // A period of zero is a timer that runs one time, as for the timers of .NET.
                Period = period == TimeSpan.Zero ? Timeout.InfiniteTimeSpan : period;
                time.Schedule(this, dueTime);
            }

            return true;
        }

        public ValueTask DisposeAsync()
        {
            Dispose();

            return ValueTask.CompletedTask;
        }
    }
}
