using Magic.Worlds;
using Xunit;

namespace Magic.Host.Tests;

/// <summary>
/// The frames of a thread, with their index and their times.
/// </summary>
/// <remarks>
/// Each frame has the next index and the real time since the one before. Its simulation time moves by the real time,
/// times the time scale.
/// </remarks>
public sealed class FrameClockTests
{
    [Fact]
    public void EachFrameHasTheNextIndex()
    {
        Frame first = FrameClock.Advance(last: null, nowSec: 1, timeScale: 1);

        Frame second = FrameClock.Advance(first, nowSec: 2, timeScale: 1);

        Assert.Equal(first.Index + 1, second.Index);
    }

    [Fact]
    public void AFrameHasTheRealTimeSinceTheOneBefore()
    {
        Frame before = FrameClock.Advance(last: null, nowSec: 1, timeScale: 1);

        Frame frame = FrameClock.Advance(before, nowSec: 3, timeScale: 1);

        Assert.Equal(2, frame.AppDeltaSec);
    }

    [Fact]
    public void TheSimulationMovesByTheRealTimeTimesTheTimeScale()
    {
        Frame before = FrameClock.Advance(last: null, nowSec: 1, timeScale: 1);

        Frame frame = FrameClock.Advance(before, nowSec: 3, timeScale: 0.5f);

        Assert.Equal(1, frame.SimDeltaSec);
    }

    [Fact]
    public void ATimeScaleOfZeroKeepsTheSimulationStill()
    {
        Frame before = FrameClock.Advance(last: null, nowSec: 1, timeScale: 1);

        Frame frame = FrameClock.Advance(before, nowSec: 3, timeScale: 0);

        Assert.Equal(before.SimSec, frame.SimSec);
    }
}
