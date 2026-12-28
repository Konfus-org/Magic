using Magic.Events;

namespace Magic.Worlds;

/// <summary>
/// One frame's clocks and messages, given to each hook that the frame runs.
/// </summary>
public readonly record struct Frame
{
    public required uint Index { get; init; }

    /// <summary>
    /// Seconds since the run started.
    /// </summary>
    /// <remarks>
    /// It keeps counting while paused, for what still updates then.
    /// </remarks>
    public required double AppSec { get; init; }

    /// <summary>
    /// Seconds since the last frame.
    /// </summary>
    /// <remarks>
    /// It keeps counting while paused.
    /// </remarks>
    public required double AppDeltaSec { get; init; }

    /// <summary>
    /// Seconds the simulation has run.
    /// </summary>
    /// <remarks>
    /// It stops while paused.
    /// </remarks>
    public required double SimSec { get; init; }

    /// <summary>
    /// Seconds the simulation moved since the last frame, or the last fixed step in a fixed step.
    /// </summary>
    /// <remarks>
    /// It is zero while paused.
    /// </remarks>
    public required double SimDeltaSec { get; init; }

    /// <summary>
    /// The messages published during the last frame.
    /// </summary>
    /// <remarks>
    /// There are none in a fixed step: take them in an update hook.
    /// </remarks>
    public FrameEvents Events { get; init; }

    public bool IsPaused { get; init; }

    // The timestamp of the first frame of the thread, which the times count from. Null before the first frame.
    internal long? StartTimestamp { get; init; }

    /// <summary>
    /// The frame after this one on the clock of its thread. The frame after <c>default</c> is the first one: it has
    /// the index 0, and the time of the thread starts with it.
    /// </summary>
    /// <remarks>
    /// The simulation moves by the real time since this frame, times <paramref name="timeScale"/>.
    /// </remarks>
    internal Frame Next(TimeProvider time, float timeScale)
    {
        if (StartTimestamp is not { } start)
        {
            return new Frame
            {
                Index = 0,
                AppSec = 0,
                AppDeltaSec = 0,
                SimSec = 0,
                SimDeltaSec = 0,
                StartTimestamp = time.GetTimestamp(),
            };
        }

        double nowSec = time.GetElapsedTime(start).TotalSeconds;
        double simDeltaSec = (nowSec - AppSec) * timeScale;

        return new Frame
        {
            Index = Index + 1,
            AppSec = nowSec,
            AppDeltaSec = nowSec - AppSec,
            SimSec = SimSec + simDeltaSec,
            SimDeltaSec = simDeltaSec,
            StartTimestamp = start,
        };
    }
}
