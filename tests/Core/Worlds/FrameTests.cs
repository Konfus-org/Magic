using Magic.Testing;
using Magic.Worlds;
using Xunit;

namespace Magic.Tests.Worlds;

/// <summary>
/// The frames of a thread, with their index and their times.
/// </summary>
/// <remarks>
/// Each frame has the next index and the real time since the one before. Its simulation time moves by the real time,
/// times the time scale.
/// </remarks>
public sealed class FrameTests
{
    private readonly FakeTime _time = new();

    [Fact]
    public void EachFrameHasTheNextIndex()
    {
        Frame first = default(Frame).Next(_time, timeScale: 1);

        Frame second = first.Next(_time, timeScale: 1);

        Assert.Equal(first.Index + 1, second.Index);
    }

    [Fact]
    public void AFrameHasTheRealTimeSinceTheOneBefore()
    {
        Frame before = default(Frame).Next(_time, timeScale: 1);
        _time.Advance(TimeSpan.FromSeconds(2));

        Frame frame = before.Next(_time, timeScale: 1);

        Assert.Equal(2, frame.AppDeltaSec);
    }

    [Fact]
    public void TheSimulationMovesByTheRealTimeTimesTheTimeScale()
    {
        Frame before = default(Frame).Next(_time, timeScale: 1);
        _time.Advance(TimeSpan.FromSeconds(2));

        Frame frame = before.Next(_time, timeScale: 0.5f);

        Assert.Equal(1, frame.SimDeltaSec);
    }

    [Fact]
    public void ATimeScaleOfZeroKeepsTheSimulationStill()
    {
        Frame before = default(Frame).Next(_time, timeScale: 1);
        _time.Advance(TimeSpan.FromSeconds(2));

        Frame frame = before.Next(_time, timeScale: 0);

        Assert.Equal(before.SimSec, frame.SimSec);
    }
}
