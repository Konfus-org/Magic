using System.Numerics;
using Magic.Ecs;
using Xunit;

namespace Magic.ScriptStreamer.Tests;

/// <summary>
/// How often a behaviour runs: each frame near a camera, and less often with the distance from the nearest one.
/// </summary>
public sealed class PacingTests
{
    [Fact]
    public void ABehaviourRunsEachFrameWhenThereIsNoCamera()
    {
        int interval = Pacing.GetIntervalFrames(new Vector3(1000, 0, 0), [], new PacingSettings());

        Assert.Equal(1, interval);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(10, 1)]
    [InlineData(11, 2)]
    [InlineData(45, 5)]
    public void TheIntervalGrowsWithTheDistanceFromTheCamera(float distance, int expected)
    {
        PacingSettings settings = new() { FullRateMetres = 10, MaxIntervalFrames = 100 };

        int interval = Pacing.GetIntervalFrames(new Vector3(distance, 0, 0), [Vector3.Zero], settings);

        Assert.Equal(expected, interval);
    }

    [Fact]
    public void TheIntervalStopsAtTheLimitOfTheSettings()
    {
        PacingSettings settings = new() { FullRateMetres = 10, MaxIntervalFrames = 4 };

        int interval = Pacing.GetIntervalFrames(new Vector3(1000, 0, 0), [Vector3.Zero], settings);

        Assert.Equal(4, interval);
    }

    [Fact]
    public void TheNearestCameraSetsTheInterval()
    {
        PacingSettings settings = new() { FullRateMetres = 10, MaxIntervalFrames = 100 };
        Vector3[] cameras = [Vector3.Zero, new Vector3(95, 0, 0)];

        int interval = Pacing.GetIntervalFrames(new Vector3(100, 0, 0), cameras, settings);

        Assert.Equal(1, interval);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(8)]
    public void AnEntityIsDueOneTimeInEachInterval(int interval)
    {
        Entity entity = new(5, 0, 0);
        int due = 0;
        for (uint frame = 0; frame < interval * 4; frame++)
        {
            if (Pacing.IsDue(entity, frame, interval))
                due++;
        }

        Assert.Equal(4, due);
    }

    [Fact]
    public void TwoEntitiesAreDueInDifferentFrames()
    {
        bool first = Pacing.IsDue(new Entity(0, 0, 0), frameIndex: 0, intervalFrames: 2);

        bool second = Pacing.IsDue(new Entity(1, 0, 0), frameIndex: 0, intervalFrames: 2);

        Assert.NotEqual(first, second);
    }
}
