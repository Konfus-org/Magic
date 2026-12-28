using Magic.Testing;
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
    private readonly FakeTime _time = new();

    [Fact]
    public void EachFrameHasTheNextIndex()
    {
        FrameClock clock = new(_time);
        Frame first = clock.Advance(timeScale: 1);

        Frame second = clock.Advance(timeScale: 1);

        Assert.Equal(first.Index + 1, second.Index);
    }

    [Fact]
    public void AFrameHasTheRealTimeSinceTheOneBefore()
    {
        FrameClock clock = new(_time);
        clock.Advance(timeScale: 1);
        _time.Advance(TimeSpan.FromSeconds(2));

        Frame frame = clock.Advance(timeScale: 1);

        Assert.Equal(2, frame.AppDeltaSec);
    }

    [Fact]
    public void TheSimulationMovesByTheRealTimeTimesTheTimeScale()
    {
        FrameClock clock = new(_time);
        clock.Advance(timeScale: 1);
        _time.Advance(TimeSpan.FromSeconds(2));

        Frame frame = clock.Advance(timeScale: 0.5f);

        Assert.Equal(1, frame.SimDeltaSec);
    }

    [Fact]
    public void ATimeScaleOfZeroKeepsTheSimulationStill()
    {
        FrameClock clock = new(_time);
        Frame before = clock.Advance(timeScale: 1);
        _time.Advance(TimeSpan.FromSeconds(2));

        Frame frame = clock.Advance(timeScale: 0);

        Assert.Equal(before.SimSec, frame.SimSec);
    }
}
