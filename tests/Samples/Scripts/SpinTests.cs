using System.Numerics;
using Magic.Ecs;
using Magic.Resources.Components;
using Magic.Samples.Code.Scripts;
using Magic.Testing;
using Magic.Worlds;
using Xunit;

namespace Magic.Samples.Tests.Scripts;

/// <summary>
/// An entity that turns in place.
/// </summary>
public sealed class SpinTests
{
    [Fact]
    public void TheEntityTurnsByItsRateInTheTimeOfTheWorld()
    {
        using TestRun run = new(FakeEcs.Register);
        World world = run.Get<World>();
        Entity entity = world.Entities.Create([new Transform()]);
        Spin spin = new() { DegreesPerSec = 45 };

        spin.Update(run.CreateNextFrame(deltaSec: 2), entity, world);

        // A quarter turn about the way up takes what was forward to the right.
        Vector3 forward = Vector3.Transform(Vector3.UnitZ, world.Entities.Get<Transform>(entity).Rotation);
        Assert.Equal(Vector3.UnitX, forward, Near.Compare);
    }

    [Fact]
    public void TheLengthOfTheAxisDoesNotChangeTheRate()
    {
        using TestRun run = new(FakeEcs.Register);
        World world = run.Get<World>();
        Entity entity = world.Entities.Create([new Transform()]);
        Spin spin = new() { DegreesPerSec = 90, Axis = new Vector3(3, 0, 0) };

        spin.Update(run.CreateNextFrame(deltaSec: 1), entity, world);

        Vector3 forward = Vector3.Transform(Vector3.UnitZ, world.Entities.Get<Transform>(entity).Rotation);
        Assert.Equal(-Vector3.UnitY, forward, Near.Compare);
    }

    [Fact]
    public void TheEntityStandsStillWhileTheWorldIsPaused()
    {
        using TestRun run = new(FakeEcs.Register);
        World world = run.Get<World>();
        Entity entity = world.Entities.Create([new Transform()]);
        Spin spin = new() { DegreesPerSec = 90 };

        spin.Update(run.CreateNextFrame(deltaSec: 1) with { SimDeltaSec = 0 }, entity, world);

        Assert.Equal(Quaternion.Identity, world.Entities.Get<Transform>(entity).Rotation);
    }

    [Fact]
    public void AnAxisOfNoLengthLeavesTheEntityAsItIs()
    {
        using TestRun run = new(FakeEcs.Register);
        World world = run.Get<World>();
        Entity entity = world.Entities.Create([new Transform()]);
        Spin spin = new() { DegreesPerSec = 90, Axis = Vector3.Zero };

        spin.Update(run.CreateNextFrame(deltaSec: 1), entity, world);

        Assert.Equal(Quaternion.Identity, world.Entities.Get<Transform>(entity).Rotation);
    }
}
