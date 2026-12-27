using System.Numerics;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Media;
using Magic.Testing;
using Magic.Worlds;
using Xunit;

namespace Magic.Tests.CLI.BuiltIn;

/// <summary>
/// <c>go-to</c> moves the player to a position, or opens a domain.
/// </summary>
[Collection<ArchWorlds>]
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
        using CliRun cli = new(Scene.Assets, Scene.Register);

        cli.Enter("go-to Yard");

        Assert.Equal([new AssetHandle<Domain>(Scene.YardId)], cli.Run.Get<World>().Domains);
    }

    [Fact]
    public void GoToWithADomainThatDoesNotOpenLeavesThePlayer()
    {
        // No gem of the run reads a domain, so the yard does not open.
        using CliRun cli = new(Scene.Assets);
        World world = cli.Run.Get<World>();
        Entity player = CreatePlayer(world);

        cli.Enter("go-to Yard 1 2 3");

        Assert.Equal(Vector3.Zero, world.Get<Transform>(player).Position);
    }

    [Fact]
    public void GoToWithADomainThatIsNotThereLeavesThePlayer()
    {
        using CliRun cli = new();
        World world = cli.Run.Get<World>();
        Entity player = CreatePlayer(world);

        cli.Enter("go-to Nowhere 1 2 3");

        Assert.Equal(Vector3.Zero, world.Get<Transform>(player).Position);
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

    [Fact]
    public void GoToWithADomainAndAPositionOpensTheDomain()
    {
        using CliRun cli = new(Scene.Assets, Scene.Register);

        cli.Enter("go-to Yard 1 2 3");

        Assert.Equal([new AssetHandle<Domain>(Scene.YardId)], cli.Run.Get<World>().Domains);
    }

    [Fact]
    public void GoToMovesThePlayerToTheEntityWithTheId()
    {
        using CliRun cli = new();
        World world = cli.Run.Get<World>();
        Entity player = CreatePlayer(world);
        Entity other = world.Create([new Transform { Position = new Vector3(1, 2, 3) }]);

        cli.Enter($"go-to {other.Id}");

        Assert.Equal(new Vector3(1, 2, 3), world.Get<Transform>(player).Position);
    }

    [Fact]
    public void GoToWithANumberOpensTheDomainWithThatIdWhenNoEntityHasIt()
    {
        using CliRun cli = new(Scene.Assets, Scene.Register);

        cli.Enter($"go-to {Scene.YardId}");

        Assert.Equal([new AssetHandle<Domain>(Scene.YardId)], cli.Run.Get<World>().Domains);
    }

    [Fact]
    public void GoToWithANumberOpensNoDomainWhenAnEntityHasThatId()
    {
        using CliRun cli = new(Scene.Assets, Scene.Register);
        World world = cli.Run.Get<World>();
        CreatePlayer(world);
        Entity[] others = [world.Create([new Transform()]), world.Create([new Transform()])];
        Assert.Contains(others, other => (ulong)other.Id == Scene.YardId);

        cli.Enter($"go-to {Scene.YardId}");

        Assert.Empty(world.Domains);
    }

    [Fact]
    public void GoToMovesThePlayerToThePartOfThatName()
    {
        using CliRun cli = new(Scene.Assets, Scene.Register);
        cli.Enter("open Yard");
        World world = cli.Run.Get<World>();
        Entity crown = cli.Run.GetEntities()[1];
        world.Mutate<Transform>(crown).Position = new Vector3(1, 2, 3);
        Entity player = CreatePlayer(world);

        cli.Enter("go-to Crown");

        Assert.Equal(new Vector3(1, 2, 3), world.Get<Transform>(player).Position);
    }

    private static Entity CreatePlayer(World world)
    {
        Tags tags = default;
        tags.Add(Tag.Player);

        return world.Create([new Transform(), tags]);
    }
}
