using System.Numerics;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Resources.Components;
using Magic.Testing;
using Magic.Worlds;
using Xunit;

namespace Magic.Tests.Ecs;

/// <summary>
/// What a gem looks up in a world.
/// </summary>
public sealed class EcsExtensionsTests
{
    [Fact]
    public void FindPlayerGivesTheTransformOfTheEntityWithTheTag()
    {
        using TestRun run = new(FakeEcs.Register);
        World world = run.Get<World>();
        Tags door = default;
        door.Add(Tag.Create("door"));
        world.Entities.Create([new Transform(), door]);
        Tags player = default;
        player.Add(Tag.Player);
        world.Entities.Create([new Transform { Position = new Vector3(1, 2, 3) }, player]);

        Transform? found = world.Entities.FindPlayer();

        Assert.Equal(new Vector3(1, 2, 3), found?.Position);
    }

    [Fact]
    public void FindPlayerGivesNullWhenNoEntityHasTheTag()
    {
        using TestRun run = new(FakeEcs.Register);
        World world = run.Get<World>();
        world.Entities.Create([new Transform(), new Tags()]);

        Transform? found = world.Entities.FindPlayer();

        Assert.Null(found);
    }
}
