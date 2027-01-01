using System.Linq;
using System.Numerics;
using System.Text.Json;
using Magic.Ecs;
using Magic.Files;
using Magic.Resources.Components;
using Magic.Samples.Code;
using Magic.Samples.Code.Scripts;
using Magic.Testing;
using Magic.Worlds;
using Xunit;

namespace Magic.Samples.Tests.Scripts;

/// <summary>
/// A light that goes the way of the sun or the moon through a day.
/// </summary>
/// <remarks>
/// The light of each test starts level and shines along +Z, which is so the west: the sun goes down there. South is -X.
/// </remarks>
public sealed class DayCycleTests
{
    [Theory]
    [InlineData(0, 0, 1, 0)]
    [InlineData(6, 0, 0, 1)]
    [InlineData(12, 0, -1, 0)]
    [InlineData(18, 0, 0, -1)]
    public void TheLightAtTheEquatorShinesFromTheEastToTheWestThroughTheDay(float hour, float x, float y, float z)
    {
        using TestRun run = new(FakeEcs.Register);
        World world = run.Get<World>();
        Entity sun = world.Entities.Create([new Transform(), new DirectionalLight()]);
        DayCycle cycle = new(new Day())
        {
            Hour = hour,
            HoursPerMinute = 0,
            Latitude = 0,
        };
        cycle.Start(sun, world);

        cycle.Update(run.CreateNextFrame(deltaSec: 1), sun, world);

        Assert.Equal(new Vector3(x, y, z), GetDirection(world, sun), Near.Compare);
    }

    [Fact]
    public void TheSunStandsInTheSouthAtNoonNorthOfTheEquator()
    {
        using TestRun run = new(FakeEcs.Register);
        World world = run.Get<World>();
        Entity sun = world.Entities.Create([new Transform(), new DirectionalLight()]);
        DayCycle cycle = new(new Day())
        {
            Hour = 12,
            HoursPerMinute = 0,
            Latitude = 30,
        };
        cycle.Start(sun, world);

        cycle.Update(run.CreateNextFrame(deltaSec: 1), sun, world);

        // 60 degrees above the horizon, so its light goes down and to the north.
        Assert.Equal(new Vector3(0.5f, -0.8660254f, 0), GetDirection(world, sun), Near.Compare);
    }

    [Fact]
    public void TheDayGoesAtItsSpeedPastMidnight()
    {
        using TestRun run = new(FakeEcs.Register);
        World world = run.Get<World>();
        Entity sun = world.Entities.Create([new Transform(), new DirectionalLight()]);
        DayCycle cycle = new(new Day()) { Hour = 23, HoursPerMinute = 4 };
        cycle.Start(sun, world);

        cycle.Update(run.CreateNextFrame(deltaSec: 30), sun, world);

        Assert.Equal(1, cycle.Hour, tolerance: 0.0001f);
    }

    [Fact]
    public void TheHourOfTheDayHoldsTheSun()
    {
        using TestRun run = new(FakeEcs.Register);
        World world = run.Get<World>();
        Entity sun = world.Entities.Create([new Transform(), new DirectionalLight { Mode = DirectionalLightMode.Sun }]);
        DayCycle cycle = new(new Day { Hour = 6 }) { Hour = 15, HoursPerMinute = 60 };
        cycle.Start(sun, world);

        cycle.Update(run.CreateNextFrame(deltaSec: 1), sun, world);

        Assert.Equal(6, cycle.Hour);
    }

    [Fact]
    public void TheHourOfTheDayHoldsTheMoonTwelveHoursFromTheSun()
    {
        using TestRun run = new(FakeEcs.Register);
        World world = run.Get<World>();
        Entity moon = world.Entities.Create([
            new Transform(),
            new DirectionalLight { Mode = DirectionalLightMode.Moon },
        ]);
        DayCycle cycle = new(new Day { Hour = 20 }) { Hour = 15, HoursPerMinute = 60 };
        cycle.Start(moon, world);

        cycle.Update(run.CreateNextFrame(deltaSec: 1), moon, world);

        Assert.Equal(8, cycle.Hour);
    }

    [Fact]
    public void APausedWorldLeavesTheEntityUnwritten()
    {
        using TestRun run = new(FakeEcs.Register);
        World world = run.Get<World>();
        Entity sun = world.Entities.Create([new Transform(), new DirectionalLight()]);
        DayCycle cycle = new(new Day()) { Hour = 9, HoursPerMinute = 60 };
        cycle.Start(sun, world);
        cycle.Update(run.CreateNextFrame(deltaSec: 1), sun, world);
        long version = world.Entities.Query<Transform>().Version;

        cycle.Update(run.CreateNextFrame(deltaSec: 1) with { SimDeltaSec = 0 }, sun, world);

        Assert.False(IsWrittenAfter(world, version));
    }

    [Fact]
    public void AStartAfterTheSunMovedKeepsItsPath()
    {
        using TestRun run = new(FakeEcs.Register);
        World world = run.Get<World>();
        Entity sun = world.Entities.Create([new Transform(), new DirectionalLight()]);
        DayCycle cycle = new(new Day())
        {
            Hour = 15,
            HoursPerMinute = 0,
            Latitude = 0,
        };
        cycle.Start(sun, world);
        cycle.Update(run.CreateNextFrame(deltaSec: 1), sun, world);
        cycle.Start(sun, world);
        cycle.Hour = 18;

        cycle.Update(run.CreateNextFrame(deltaSec: 1), sun, world);

        Assert.Equal(-Vector3.UnitZ, GetDirection(world, sun), Near.Compare);
    }

    [Fact]
    public void ASaveKeepsThePathOfTheSun()
    {
        using TestRun run = new(FakeEcs.Register, Registration.Register);
        World world = run.Get<World>();
        Entity sun = world.Entities.Create([new Transform(), new DirectionalLight()]);
        DayCycle cycle = new(new Day());
        cycle.Start(sun, world);

        JsonElement saved = Saves.Write(run.Get<JsonFormat>(), cycle);

        Assert.Subset(
            saved.EnumerateObject().Select(member => member.Name).ToHashSet(),
            new HashSet<string> { "noon", "axis", "west" }
        );
    }

    // The way that the light of the entity shines.
    private static Vector3 GetDirection(World world, Entity entity) =>
        Vector3.Transform(Vector3.UnitZ, world.Entities.Get<Transform>(entity).Rotation);

    // Whether a transform was written after the query that had the version.
    private static bool IsWrittenAfter(World world, long version)
    {
        bool isWritten = false;
        foreach (EcsChunk<Transform> chunk in world.Entities.Query<Transform>())
        {
            isWritten |= chunk.Written > version;
        }

        return isWritten;
    }
}
