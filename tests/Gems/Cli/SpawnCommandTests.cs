using System.Numerics;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Testing;
using Magic.Worlds;
using Xunit;

namespace Magic.Cli.Tests;

/// <summary>
/// <c>spawn</c> puts a prefab in the world, and prints the ids of its entities.
/// </summary>
public sealed class SpawnCommandTests
{
    [Fact]
    public void SpawnPrintsTheIdOfEachEntityOfThePrefab()
    {
        using CliRun cli = new(Scene.Register);
        Scene.Write(cli.Run);

        cli.Enter("spawn Tree 1 2 3");

        Assert.Equal(2, cli.LastResult?["entities"]?.AsArray().Count);
    }

    [Fact]
    public void SpawnPutsThePrefabAtThePosition()
    {
        using CliRun cli = new(Scene.Register);
        Scene.Write(cli.Run);

        cli.Enter("spawn Tree 1 2 3");

        Assert.All(GetPositions(cli.Run.Get<World>()), position => Assert.Equal(new Vector3(1, 2, 3), position));
    }

    [Fact]
    public void SpawnWithNoPositionAndNoPlayerPutsThePrefabAtTheOrigin()
    {
        using CliRun cli = new(Scene.Register);
        Scene.Write(cli.Run);

        cli.Enter("spawn Tree");

        Assert.All(GetPositions(cli.Run.Get<World>()), position => Assert.Equal(Vector3.Zero, position));
    }

    [Fact]
    public void SpawnOfAPositionThatIsNotThreeNumbersMakesNoEntity()
    {
        using CliRun cli = new(Scene.Register);
        Scene.Write(cli.Run);

        cli.Enter("spawn Tree 1 2");

        Assert.Empty(GetPositions(cli.Run.Get<World>()));
    }

    [Fact]
    public void SpawnOfAPrefabThatTheRunDoesNotHaveMakesNoEntity()
    {
        using CliRun cli = new(Scene.Register);

        cli.Enter("spawn Rock 1 2 3");

        Assert.Empty(GetPositions(cli.Run.Get<World>()));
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
