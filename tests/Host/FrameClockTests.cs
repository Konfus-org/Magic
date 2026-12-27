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
        FrameClock clock = new();
        Frame first = clock.Next(nowSec: 1, timeScale: 1);

        Frame second = clock.Next(nowSec: 2, timeScale: 1);

        Assert.Equal(first.Index + 1, second.Index);
    }

    [Fact]
    public void AFrameHasTheRealTimeSinceTheOneBefore()
    {
        FrameClock clock = new();
        clock.Next(nowSec: 1, timeScale: 1);

        Frame frame = clock.Next(nowSec: 3, timeScale: 1);

        Assert.Equal(2, frame.AppDeltaSec);
    }

    [Fact]
    public void TheSimulationMovesByTheRealTimeTimesTheTimeScale()
    {
        FrameClock clock = new();
        clock.Next(nowSec: 1, timeScale: 1);

        Frame frame = clock.Next(nowSec: 3, timeScale: 0.5f);

        Assert.Equal(1, frame.SimDeltaSec);
    }

    [Fact]
    public void ATimeScaleOfZeroKeepsTheSimulationStill()
    {
        FrameClock clock = new();
        Frame before = clock.Next(nowSec: 1, timeScale: 1);

        Frame frame = clock.Next(nowSec: 3, timeScale: 0);

        Assert.Equal(before.SimSec, frame.SimSec);
    }
}
