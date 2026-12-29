using System.Numerics;
using Magic.Ecs;
using Xunit;

namespace Magic.CSharpScripting.Tests;

/// <summary>
/// How often a behavior runs: each frame near a camera, and less often with the distance from the nearest one.
/// </summary>
public sealed class PacingTests
{
    [Fact]
    public void ABehaviorRunsEachFrameWhenThereIsNoCamera()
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
    [InlineData(0, 0u, 3, true)]
    [InlineData(0, 1u, 3, false)]
    [InlineData(0, 2u, 3, false)]
    [InlineData(0, 3u, 3, true)]
    [InlineData(1, 0u, 3, false)]
    [InlineData(1, 2u, 3, true)]
    [InlineData(5, 4u, 1, true)]
    public void AnEntityIsDueInOneFrameOfEachIntervalByItsId(int id, uint frame, int interval, bool expected)
    {
        Entity entity = new(id, 0, 0);

        bool isDue = Pacing.IsDue(entity, frame, interval);

        Assert.Equal(expected, isDue);
    }
}
