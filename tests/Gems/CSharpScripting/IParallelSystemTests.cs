using System.Numerics;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Projects;
using Magic.Testing;
using Magic.Worlds;
using Xunit;

namespace Magic.CSharpScripting.Tests;

/// <summary>
/// A system that the ECS runs over the chunks of its components on more than one thread.
/// </summary>
[Collection<ArchWorlds>]
public sealed class IParallelSystemTests
{
    [Fact]
    public void AParallelSystemOfOneComponentGetsEachEntityWithIt()
    {
        using TestRun run = new(ArchEcs.Registration.Register);
        World world = run.Get<World>();
        Entity first = world.Create([new Transform()]);
        Entity second = world.Create([new Transform(), new Tags()]);
        Magic.Scripting.ISystem system = new Lift();

        system.Run(run.CreateNextFrame(), world);

        Assert.Equal((1, 1), (world.Get<Transform>(first).Position.Y, world.Get<Transform>(second).Position.Y));
    }

    [Fact]
    public void AParallelSystemOfTwoComponentsLeavesAnEntityWithOneOfThem()
    {
        using TestRun run = new(ArchEcs.Registration.Register);
        World world = run.Get<World>();
        Entity plain = world.Create([new Transform()]);
        world.Create([new Transform(), new Tags()]);
        Magic.Scripting.ISystem system = new LiftTagged();

        system.Run(run.CreateNextFrame(), world);

        Assert.Equal(0, world.Get<Transform>(plain).Position.Y);
    }

    [Fact]
    public void AParallelSystemOfTwoComponentsGetsAnEntityWithBoth()
    {
        using TestRun run = new(ArchEcs.Registration.Register);
        World world = run.Get<World>();
        Entity tagged = world.Create([new Transform(), new Tags()]);
        Magic.Scripting.ISystem system = new LiftTagged();

        system.Run(run.CreateNextFrame(), world);

        Assert.Equal(1, world.Get<Transform>(tagged).Position.Y);
    }

    // Moves each transform one metre up.
    private sealed class Lift : IParallelSystem<Transform>
    {
        public void Run(in Frame frame, EcsMutableChunk<Transform> chunk)
        {
            foreach (ref Transform transform in chunk.First)
            {
                transform.Position += Vector3.UnitY;
            }
        }
    }

    // Moves each transform that has tags one metre up.
    private sealed class LiftTagged : IParallelSystem<Transform, Tags>
    {
        public void Run(in Frame frame, EcsMutableChunk<Transform, Tags> chunk)
        {
            foreach (ref Transform transform in chunk.First)
            {
                transform.Position += Vector3.UnitY;
            }
        }
    }
}
