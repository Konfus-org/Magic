using System.Numerics;
using Magic.Ecs;
using Magic.Resources.Components;
using Magic.Testing;
using Magic.Worlds;
using Xunit;

namespace Magic.CSharpScripting.Tests;

/// <summary>
/// A system over the entities that have its components.
/// </summary>
[Collection<ArchWorlds>]
public sealed class ISystemTests
{
    [Fact]
    public void ASystemOfOneComponentGetsEachEntityWithIt()
    {
        using TestRun run = new(ArchEcs.Registration.Register);
        World world = run.Get<World>();
        Entity first = world.Entities.Create([new Transform()]);
        Entity second = world.Entities.Create([new Transform(), new Tags()]);
        Scripting.ISystem system = new Lift();

        system.Run(run.CreateNextFrame(), world);

        Assert.Equal(
            (1, 1),
            (world.Entities.Get<Transform>(first).Position.Y, world.Entities.Get<Transform>(second).Position.Y)
        );
    }

    [Fact]
    public void ASystemOfTwoComponentsGetsOnlyTheEntitiesWithBoth()
    {
        using TestRun run = new(ArchEcs.Registration.Register);
        World world = run.Get<World>();
        Entity plain = world.Entities.Create([new Transform()]);
        Entity tagged = world.Entities.Create([new Transform(), new Tags()]);
        Scripting.ISystem system = new LiftTagged();

        system.Run(run.CreateNextFrame(), world);

        Assert.Equal(
            (0, 1),
            (world.Entities.Get<Transform>(plain).Position.Y, world.Entities.Get<Transform>(tagged).Position.Y)
        );
    }

    // Moves each transform one metre up.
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

    // Moves each transform that has tags one metre up.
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
