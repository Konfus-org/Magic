namespace Magic.Testing;

/// <summary>
/// A clock that stands still until the test moves it on.
/// </summary>
/// <remarks>
/// It starts at the time of the first write of a <see cref="MemoryFileSystem"/>, so the age of a file is what the test
/// moves the clock on by. Its local time is UTC, so a test reads the same time on each machine.
/// </remarks>
public sealed class FakeTime : TimeProvider
{
    private readonly Lock _lock = new();

    private readonly List<FakeTimer> _timers = [];

    // The UTC time. It is also the timestamp, which so is never 0, as 0 means "no start" where a time is recorded.
    private long _ticks = MemoryFileSystem.FirstWrite.Ticks;

    /// <summary>
    /// Whether a timer waits for the clock.
    /// </summary>
    /// <remarks>
    /// Work on another thread makes its timer some time after the test started it. A test waits for this before it
    /// moves the clock on, so that the timer counts from the time that the test expects.
    /// </remarks>
    public bool HasTimer
    {
        get
        {
            lock (_lock)
                return _timers.Count > 0;
        }
    }

    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp() => Volatile.Read(ref _ticks);

    public override DateTimeOffset GetUtcNow() => new(GetTimestamp(), TimeSpan.Zero);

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
