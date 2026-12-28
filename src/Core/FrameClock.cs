using Magic.Worlds;

namespace Magic;

/// <summary>
/// Makes the frames of one thread, each from the one before.
/// </summary>
/// <remarks>
/// The time of the thread starts with its first frame, not with what was loaded before it.
/// </remarks>
internal sealed class FrameClock(TimeProvider time)
{
    private long? _startTimestamp;

    private Frame? _last;

    /// <summary>
    /// The next frame. The first one has the index 0. The simulation moves by the real time since the last frame,
    /// times <paramref name="timeScale"/>.
    /// </summary>
    public Frame Advance(float timeScale)
    {
        _startTimestamp ??= time.GetTimestamp();
        double nowSec = time.GetElapsedTime(_startTimestamp.Value).TotalSeconds;
        Frame before = _last ?? default;
        double simDeltaSec = (nowSec - before.AppSec) * timeScale;

        Frame frame = new()
        {
            Index = _last is null ? 0 : before.Index + 1,
            AppSec = nowSec,
            AppDeltaSec = nowSec - before.AppSec,
            SimSec = before.SimSec + simDeltaSec,
            SimDeltaSec = simDeltaSec,
        };
        _last = frame;

        return frame;
    }
}
