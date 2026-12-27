using System.Linq;
using System.Numerics;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Testing;
using Magic.Worlds;
using Xunit;

namespace Magic.Tests.CLI.BuiltIn;

/// <summary>
/// <c>spawn</c> puts a prefab in the world, and prints the ids of its entities.
/// </summary>
public sealed class SpawnCommandTests
{
    [Fact]
    public void SpawnPrintsTheIdOfEachEntityOfThePrefab()
    {
        using CliRun cli = new(Scene.Assets, Scene.Register);

        cli.Enter("spawn Tree 1 2 3");

        Assert.Equal(
            cli.Run.GetEntities().Select(static entity => entity.Id),
            (cli.LastResult?["entities"]?.AsArray() ?? []).Select(static id => (int?)id ?? 0)
        );
    }

    [Fact]
    public void SpawnPutsThePrefabAtThePosition()
    {
        using CliRun cli = new(Scene.Assets, Scene.Register);

        cli.Enter("spawn Tree 1 2 3");

        Assert.Equal([new Vector3(1, 2, 3), new Vector3(1, 2, 3)], GetPositions(cli.Run.Get<World>()));
    }

    [Fact]
    public void SpawnWithNoPositionAndNoPlayerPutsThePrefabAtTheOrigin()
    {
        using CliRun cli = new(Scene.Assets, Scene.Register);

        cli.Enter("spawn Tree");

        Assert.Equal([Vector3.Zero, Vector3.Zero], GetPositions(cli.Run.Get<World>()));
    }

    [Fact]
    public void SpawnOfAPositionThatIsNotThreeNumbersFailsWithTheCount()
    {
        using CliRun cli = new(Scene.Assets, Scene.Register);

        cli.Enter("spawn Tree 1 2");

        Assert.Contains("not 2", Assert.Single(cli.Errors), StringComparison.Ordinal);
    }

    [Fact]
    public void SpawnOfAPrefabThatTheRunDoesNotHaveFailsWithItsName()
    {
        using CliRun cli = new(Scene.Register);

        cli.Enter("spawn Rock 1 2 3");

        Assert.Contains("Rock", Assert.Single(cli.Errors), StringComparison.Ordinal);
    }

    [Fact]
    public void SpawnWithNoPositionPutsThePrefabInFrontOfThePlayer()
    {
        using CliRun cli = new(Scene.Assets, Scene.Register);
        World world = cli.Run.Get<World>();
        Tags tags = default;
        tags.Add(Tag.Player);
        Entity player = world.Create([tags, new Transform { Position = new Vector3(5, 0, 10) }]);

        cli.Enter("spawn Tree");

        Assert.Equal(
            [(5f, true), (5f, true)],
            cli.Run.GetEntities()
                .Remove(player)
                .Select(spawned => world.Get<Transform>(spawned).Position)
                .Select(static position => (position.X, position.Z > 10))
        );
    }

    private static List<Vector3> GetPositions(World world)
    {
        List<Vector3> positions = [];
        foreach (EcsChunk<Transform> chunk in world.Query<Transform>())
        {
            foreach (Transform transform in chunk.First)
            {
                positions.Add(transform.Position);
            }
        }

        return positions;
    }
}
