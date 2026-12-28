namespace Magic;

/// <summary>
/// A scope that Magic does not close in: while it is open, <see cref="AppProcess.Exit"/> waits, up to the scope's time limit.
/// </summary>
/// <remarks>
/// <para>
/// The exit goes on when the last open scope ends or passes its limit.
/// </para>
/// <para>
/// Open it around work that a close must not cut off, such as a file that is half written:
/// </para>
/// <code>
/// using MustFinish finish = new(app.Process, "the error report", TimeSpan.FromMinutes(1));
/// </code>
/// <para>
/// The limit counts from when the scope opens. Give a limit that the work never needs when it goes well, so that only
/// work that hangs reaches it. The exit then logs a warning with the scope's <c>name</c> and does not wait for it
/// longer. A restart, a new project and a crash do not wait, so the work must still clean up after a cancel. End it on
/// any thread; a second <see cref="Dispose"/> does nothing.
/// </para>
/// </remarks>
public sealed class MustFinish : IDisposable
{
    private readonly AppProcess _process;

    private int _isEnded;

    /// <param name="process">The process whose exit waits.</param>
    /// <param name="name">What the work is, which the log shows.</param>
    /// <param name="limit">The longest time that the exit waits for the work, from now. More than zero and at most an
    /// hour.</param>
    public MustFinish(AppProcess process, string name, TimeSpan limit)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(limit, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, TimeSpan.FromHours(1));
        _process = process;
        Name = name;
        Limit = limit;
        process.StartMustFinish(this);
    }

    internal string Name { get; }

    internal TimeSpan Limit { get; }

    // When the scope opened, on the clock of the process, which sets it.
    internal long StartedTimestamp { get; set; }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _isEnded, 1) == 0)
            _process.EndMustFinish(this);
    }
}
