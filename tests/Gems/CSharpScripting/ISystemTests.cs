using System.Numerics;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Projects;
using Magic.Testing;
using Magic.Worlds;
using Xunit;

namespace Magic.CSharpScripting.Tests;

/// <summary>
/// A system over the entities that have its components.
/// </summary>
public sealed class ISystemTests
{
    [Fact]
    public void ASystemOfOneComponentGetsEachEntityWithIt()
    {
        using TestRun run = new(ArchEcs.Registration.Register);
        World world = run.Get<World>();
        Entity first = world.Create([new Transform()]);
        Entity second = world.Create([new Transform(), new Tags()]);
        Magic.Scripting.ISystem system = new Lift();

        system.Run(run.NextFrame(), world);

        Assert.Equal((1, 1), (world.Get<Transform>(first).Position.Y, world.Get<Transform>(second).Position.Y));
    }

    [Fact]
    public void ASystemOfTwoComponentsLeavesAnEntityWithOneOfThem()
    {
        using TestRun run = new(ArchEcs.Registration.Register);
        World world = run.Get<World>();
        Entity plain = world.Create([new Transform()]);
        world.Create([new Transform(), new Tags()]);
        Magic.Scripting.ISystem system = new LiftTagged();

        system.Run(run.NextFrame(), world);

        Assert.Equal(0, world.Get<Transform>(plain).Position.Y);
    }

    [Fact]
    public void ASystemOfTwoComponentsGetsAnEntityWithBoth()
    {
        using TestRun run = new(ArchEcs.Registration.Register);
        World world = run.Get<World>();
        Entity tagged = world.Create([new Transform(), new Tags()]);
        Magic.Scripting.ISystem system = new LiftTagged();

        system.Run(run.NextFrame(), world);

        Assert.Equal(1, world.Get<Transform>(tagged).Position.Y);
    }

    /// <summary>
    /// Moves each transform one metre up.
    /// </summary>
    private sealed class Lift : ISystem<Transform>
    {
        public void Run(in Frame frame, EcsQuery<EcsMutableChunk<Transform>> entities)
        {
            foreach (EcsMutableChunk<Transform> chunk in entities)
            {
                foreach (ref Transform transform in chunk.First)
                {
                    transform.Position += Vector3.UnitY;
                }
            }
        }
    }

    /// <summary>
    /// Moves each transform that has tags one metre up.
    /// </summary>
    private sealed class LiftTagged : ISystem<Transform, Tags>
    {
        public void Run(in Frame frame, EcsQuery<EcsMutableChunk<Transform, Tags>> entities)
        {
            foreach (EcsMutableChunk<Transform, Tags> chunk in entities)
            {
                foreach (ref Transform transform in chunk.First)
                {
                    transform.Position += Vector3.UnitY;
                }
            }
        }
    }
}
