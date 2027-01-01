using Magic.Ecs;
using Magic.Files;
using Magic.Resources.Components;
using Magic.Samples.Code.Scripts;
using Magic.Testing;
using Magic.Worlds;
using Xunit;

namespace Magic.Samples.Tests.Scripts;

/// <summary>
/// A point light that flickers.
/// </summary>
public sealed class FlickerTests
{
    [Theory]
    [InlineData(0.2, 101, 150)]
    [InlineData(0.5, 50, 99)]
    public void TheLightGoesUpAndDownByNoMoreThanTheDepth(double simSec, float low, float high)
    {
        using TestRun run = new(FakeEcs.Register);
        World world = run.Get<World>();
        Entity entity = world.Entities.Create([new PointLight { Intensity = 100 }]);
        Flicker flicker = new() { Depth = 0.5f };
        flicker.Start(entity, world);

        flicker.Update(run.CreateNextFrame() with { SimSec = simSec }, entity, world);

        Assert.InRange(world.Entities.Get<PointLight>(entity).Intensity, low, high);
    }

    [Fact]
    public void ADepthOfNothingHoldsTheIntensityThatTheLightStartedWith()
    {
        using TestRun run = new(FakeEcs.Register);
        World world = run.Get<World>();
        Entity entity = world.Entities.Create([new PointLight { Intensity = 100 }]);
        Flicker flicker = new() { Depth = 0 };
        flicker.Start(entity, world);
        world.Entities.Mutate<PointLight>(entity).Intensity = 40;

        flicker.Update(run.CreateNextFrame() with { SimSec = 0.2 }, entity, world);

        Assert.Equal(100, world.Entities.Get<PointLight>(entity).Intensity);
    }

    [Fact]
    public void ACopyFromASaveFlickersAroundTheFirstIntensity()
    {
        using TestRun run = new(FakeEcs.Register, Code.Registration.Register);
        World world = run.Get<World>();
        Entity entity = world.Entities.Create([new PointLight { Intensity = 100 }]);
        Flicker saved = new() { Depth = 0 };
        saved.Start(entity, world);
        world.Entities.Mutate<PointLight>(entity).Intensity = 40;
        Flicker copy = Saves.Copy(run.Get<JsonFormat>(), saved);
        copy.Start(entity, world);

        copy.Update(run.CreateNextFrame() with { SimSec = 0.2 }, entity, world);

        Assert.Equal(100, world.Entities.Get<PointLight>(entity).Intensity);
    }
}
