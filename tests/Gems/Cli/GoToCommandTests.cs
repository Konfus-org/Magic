using System.Numerics;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Media;
using Magic.Testing;
using Magic.Worlds;
using Xunit;

namespace Magic.Cli.Tests;

/// <summary>
/// <c>go-to</c> moves the player to a position, or opens a domain.
/// </summary>
public sealed class GoToCommandTests
{
    [Fact]
    public void GoToMovesThePlayerToThePosition()
    {
        using CliRun cli = new();
        World world = cli.Run.Get<World>();
        Entity player = CreatePlayer(world);

        cli.Enter("go-to 1 2 3");

        Assert.Equal(new Vector3(1, 2, 3), world.Get<Transform>(player).Position);
    }

    [Fact]
    public void GoToLeavesAnEntityThatIsNotThePlayer()
    {
        using CliRun cli = new();
        World world = cli.Run.Get<World>();
        CreatePlayer(world);
        Entity other = world.Create([new Transform()]);

        cli.Enter("go-to 1 2 3");

        Assert.Equal(Vector3.Zero, world.Get<Transform>(other).Position);
    }

    [Fact]
    public void GoToWithOneWordOpensTheDomainOfThatName()
    {
        using CliRun cli = new(Scene.Register);
        Scene.Write(cli.Run);

        cli.Enter("go-to Yard");

        Assert.Equal([new AssetHandle<Domain>(Scene.YardId)], cli.Run.Get<World>().Domains);
    }

    [Fact]
    public void GoToWithTwoWordsMovesNothing()
    {
        using CliRun cli = new();
        World world = cli.Run.Get<World>();
        Entity player = CreatePlayer(world);

        cli.Enter("go-to 1 2");

        Assert.Equal(Vector3.Zero, world.Get<Transform>(player).Position);
    }

    private static Entity CreatePlayer(World world)
    {
        Tags tags = default;
        tags.Add(Tag.Player);

        return world.Create([new Transform(), tags]);
    }
}
