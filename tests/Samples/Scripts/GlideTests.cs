using System.Numerics;
using Magic.Ecs;
using Magic.Files;
using Magic.Resources.Components;
using Magic.Samples.Code.Scripts;
using Magic.Testing;
using Magic.Worlds;
using Xunit;

namespace Magic.Samples.Tests.Scripts;

/// <summary>
/// An entity that moves along its own axes.
/// </summary>
public sealed class GlideTests
{
    // An entity that faces +X has -Z on its right.
    private static Quaternion FacesRight => Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2);

    [Fact]
    public void TheEntityMovesToItsOwnRight()
    {
        using TestRun run = new(FakeEcs.Register);
        World world = run.Get<World>();
        Entity entity = world.Entities.Create([new Transform { Rotation = FacesRight }]);
        Glide glide = new() { MetresPerSec = 2 };

        glide.Update(run.CreateNextFrame(deltaSec: 1.5), entity, world);

        Assert.Equal(new Vector3(0, 0, -3), world.Entities.Get<Transform>(entity).Position, Near.Compare);
    }

    [Fact]
    public void TheEntityMovesTheWayItFaces()
    {
        using TestRun run = new(FakeEcs.Register);
        World world = run.Get<World>();
        Entity entity = world.Entities.Create([new Transform { Rotation = FacesRight }]);
        Glide glide = new() { MetresPerSec = 0, ForwardMetresPerSec = 2 };

        glide.Update(run.CreateNextFrame(deltaSec: 1.5), entity, world);

        Assert.Equal(new Vector3(3, 0, 0), world.Entities.Get<Transform>(entity).Position, Near.Compare);
    }

    [Fact]
    public void TheEntityStandsStillWhileTheWorldIsPaused()
    {
        using TestRun run = new(FakeEcs.Register);
        World world = run.Get<World>();
        Entity entity = world.Entities.Create([new Transform()]);
        Glide glide = new() { MetresPerSec = 2 };

        glide.Update(run.CreateNextFrame(deltaSec: 1) with { SimDeltaSec = 0 }, entity, world);

        Assert.Equal(Vector3.Zero, world.Entities.Get<Transform>(entity).Position);
    }

    [Fact]
    public void TheEntityStaysWhereItIsAfterItsSeconds()
    {
        using TestRun run = new(FakeEcs.Register);
        World world = run.Get<World>();
        Entity entity = world.Entities.Create([new Transform()]);
        Glide glide = new() { MetresPerSec = 2, Seconds = 1 };
        glide.Update(run.CreateNextFrame(deltaSec: 1), entity, world);

        glide.Update(run.CreateNextFrame(deltaSec: 1), entity, world);

        Assert.Equal(new Vector3(2, 0, 0), world.Entities.Get<Transform>(entity).Position, Near.Compare);
    }

    [Fact]
    public void ALongFrameDoesNotMoveTheEntityPastItsEnd()
    {
        using TestRun run = new(FakeEcs.Register);
        World world = run.Get<World>();
        Entity entity = world.Entities.Create([new Transform()]);
        Glide glide = new() { MetresPerSec = 2, Seconds = 1 };

        glide.Update(run.CreateNextFrame(deltaSec: 4), entity, world);

        Assert.Equal(new Vector3(2, 0, 0), world.Entities.Get<Transform>(entity).Position, Near.Compare);
    }

    [Fact]
    public void ACopyFromASaveMovesOnlyForTheSecondsThatAreLeft()
    {
        using TestRun run = new(FakeEcs.Register, Code.Registration.Register);
        World world = run.Get<World>();
        Entity entity = world.Entities.Create([new Transform()]);
        Glide saved = new() { MetresPerSec = 2, Seconds = 3 };
        saved.Update(run.CreateNextFrame(deltaSec: 2), entity, world);
        Glide copy = Saves.Copy(run.Get<JsonFormat>(), saved);

        copy.Update(run.CreateNextFrame(deltaSec: 2), entity, world);

        Assert.Equal(new Vector3(6, 0, 0), world.Entities.Get<Transform>(entity).Position, Near.Compare);
    }
}
