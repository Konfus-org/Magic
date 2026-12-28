using Magic.Worlds;

namespace Magic;

/// <summary>
/// Makes the frames of one thread from the time of its clock, each from the one before.
/// </summary>
internal static class FrameClock
{
    /// <summary>
    /// The frame at <paramref name="nowSec"/> on the clock of the thread, after <paramref name="last"/>.
    /// </summary>
    /// <remarks>
    /// The first one has the index 0. The simulation moves by the real time since the last frame, times
    /// <paramref name="timeScale"/>.
    /// </remarks>
    public static Frame Advance(Frame? last, double nowSec, float timeScale)
    {
        Frame before = last ?? default;
        double simDeltaSec = (nowSec - before.AppSec) * timeScale;

        return new()
        {
            Index = last is null ? 0 : before.Index + 1,
            AppSec = nowSec,
            AppDeltaSec = nowSec - before.AppSec,
            SimSec = before.SimSec + simDeltaSec,
            SimDeltaSec = simDeltaSec,
        };
    }
}
