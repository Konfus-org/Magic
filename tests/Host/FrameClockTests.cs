using Magic.Projects;
using Xunit;

namespace Magic.Host.Tests;

/// <summary>
/// The frames of a thread: each has the next index, the real time since the one before, and a simulation time that
/// moves by the real time, times the time scale.
/// </summary>
public sealed class FrameClockTests
{
    [Fact]
    public void EachFrameHasTheNextIndex()
    {
        Frame first = FrameClock.Next(last: null, nowSec: 1, timeScale: 1);

        Frame second = FrameClock.Next(first, nowSec: 2, timeScale: 1);

        Assert.Equal(first.Index + 1, second.Index);
    }

    [Fact]
    public void AFrameHasTheRealTimeSinceTheOneBefore()
    {
        Frame before = FrameClock.Next(last: null, nowSec: 1, timeScale: 1);

        Frame frame = FrameClock.Next(before, nowSec: 3, timeScale: 1);

        Assert.Equal(2, frame.AppDeltaSec);
    }

    [Fact]
    public void TheSimulationMovesByTheRealTimeTimesTheTimeScale()
    {
        Frame before = FrameClock.Next(last: null, nowSec: 1, timeScale: 1);

        Frame frame = FrameClock.Next(before, nowSec: 3, timeScale: 0.5f);

        Assert.Equal(1, frame.SimDeltaSec);
    }

    [Fact]
    public void ATimeScaleOfZeroKeepsTheSimulationStill()
    {
        Frame before = FrameClock.Next(last: null, nowSec: 1, timeScale: 1);

        Frame frame = FrameClock.Next(before, nowSec: 3, timeScale: 0);

        Assert.Equal(before.SimSec, frame.SimSec);
    }
}
