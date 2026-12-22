using Magic.Projects;

namespace Magic;

/// <summary>
/// Makes the frames of one thread from the time of its clock, each from the one before.
/// </summary>
internal sealed class FrameClock
{
    private Frame _last;

    private bool _hasFrame;

    /// <summary>
    /// The frame at <paramref name="nowSec"/> on the clock of the thread. The first one has the index 0. The simulation
    /// moves by the real time since the last frame, times <paramref name="timeScale"/>.
    /// </summary>
    public Frame Next(double nowSec, float timeScale)
    {
        double simDeltaSec = (nowSec - _last.AppSec) * timeScale;
        _last = new()
        {
            Index = _hasFrame ? _last.Index + 1 : 0,
            AppSec = nowSec,
            AppDeltaSec = nowSec - _last.AppSec,
            SimSec = _last.SimSec + simDeltaSec,
            SimDeltaSec = simDeltaSec,
        };
        _hasFrame = true;

        return _last;
    }
}
