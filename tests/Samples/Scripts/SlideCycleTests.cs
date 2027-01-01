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
/// An entity that slides open and closed.
/// </summary>
public sealed class SlideCycleTests
{
    // The cycle of 12 seconds is closed for 4, opens in 2, is open for 4 and closes in 2.
    [Theory]
    [InlineData(1, 10)]
    [InlineData(4.5, 10.3125)]
    [InlineData(5, 11)]
    [InlineData(8, 12)]
    [InlineData(10.5, 11.6875)]
    [InlineData(13, 10)]
    [InlineData(20, 12)]
    public void TheTimeOfTheWorldSaysHowFarTheEntityIsOpen(double simSec, float expectedX)
    {
        using TestRun run = new(FakeEcs.Register);
        World world = run.Get<World>();
        Entity entity = world.Entities.Create([new Transform { Position = new Vector3(10, 0, 0) }]);
        SlideCycle slide = CreateSlide();
        slide.Start(entity, world);

        // The update must move the entity back from here.
        world.Entities.Mutate<Transform>(entity).Position = new Vector3(50, 0, 0);

        slide.Update(run.CreateNextFrame() with { SimSec = simSec }, entity, world);

        Assert.Equal(new Vector3(expectedX, 0, 0), world.Entities.Get<Transform>(entity).Position, Near.Compare);
    }

    [Fact]
    public void TheEntityOpensToItsOwnRight()
    {
        using TestRun run = new(FakeEcs.Register);
        World world = run.Get<World>();
        Quaternion facesRight = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2);
        Entity entity = world.Entities.Create([new Transform { Rotation = facesRight }]);
        SlideCycle slide = CreateSlide();
        slide.Start(entity, world);

        slide.Update(run.CreateNextFrame() with { SimSec = 8 }, entity, world);

        Assert.Equal(new Vector3(0, 0, -2), world.Entities.Get<Transform>(entity).Position, Near.Compare);
    }

    [Fact]
    public void ACopyFromASaveClosesWhereTheEntityFirstStarted()
    {
        using TestRun run = new(FakeEcs.Register, Code.Registration.Register);
        World world = run.Get<World>();
        Entity entity = world.Entities.Create([new Transform { Position = new Vector3(10, 0, 0) }]);
        SlideCycle saved = CreateSlide();
        saved.Start(entity, world);
        saved.Update(run.CreateNextFrame() with { SimSec = 8 }, entity, world);
        SlideCycle copy = Saves.Copy(run.Get<JsonFormat>(), saved);
        copy.Start(entity, world);

        copy.Update(run.CreateNextFrame() with { SimSec = 1 }, entity, world);

        Assert.Equal(new Vector3(10, 0, 0), world.Entities.Get<Transform>(entity).Position, Near.Compare);
    }

    private static SlideCycle CreateSlide() =>
        new()
        {
            OpenMetres = 2,
            HoldSec = 4,
            SlideSec = 2,
        };
}
