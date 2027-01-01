using System.Linq;
using System.Numerics;
using Magic.Ecs;
using Magic.Media;
using Magic.Resources.Components;
using Magic.Testing;
using Magic.Worlds;
using Xunit;

namespace Magic.Tests.CLI.BuiltIn;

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
        Entity player = Scene.CreatePlayer(world, new Transform());

        cli.Enter("go-to 1 2 3");

        Assert.Equal(new Vector3(1, 2, 3), world.Entities.Get<Transform>(player).Position);
    }

    [Fact]
    public void GoToLeavesAnEntityThatIsNotThePlayer()
    {
        using CliRun cli = new();
        World world = cli.Run.Get<World>();
        Scene.CreatePlayer(world, new Transform());
        Entity other = world.Entities.Create([new Transform()]);

        cli.Enter("go-to 1 2 3");

        Assert.Equal(Vector3.Zero, world.Entities.Get<Transform>(other).Position);
    }

    [Fact]
    public void GoToWithOneWordOpensTheDomainOfThatName()
    {
        using CliRun cli = new(Scene.Assets, Scene.Register);

        cli.Enter("go-to Yard");

        Assert.Equal(
            [new AssetHandle<Domain>(Scene.YardId)],
            cli.Run.Get<World>().Domains.Select(static domain => domain.Asset)
        );
    }

    [Fact]
    public void GoToWithADomainThatDoesNotOpenKeepsThePlayerInItsPlace()
    {
        // No gem of the run reads a domain, so the yard does not open.
        using CliRun cli = new(Scene.Assets);
        World world = cli.Run.Get<World>();
        Entity player = Scene.CreatePlayer(world, new Transform());

        cli.Enter("go-to Yard 1 2 3");

        Assert.Equal(Vector3.Zero, world.Entities.Get<Transform>(player).Position);
    }

    [Fact]
    public void GoToWithADomainThatDoesNotOpenFailsWithItsName()
    {
        // No gem of the run reads a domain, so the yard does not open.
        using CliRun cli = new(Scene.Assets);
        Scene.CreatePlayer(cli.Run.Get<World>(), new Transform());

        cli.Enter("go-to Yard 1 2 3");

        Assert.Contains("Yard did not open", Assert.Single(cli.Errors), StringComparison.Ordinal);
    }

    [Fact]
    public void GoToWithADomainThatIsNotThereFailsWithItsName()
    {
        using CliRun cli = new();
        Scene.CreatePlayer(cli.Run.Get<World>(), new Transform());

        cli.Enter("go-to Nowhere 1 2 3");

        Assert.Contains("Nowhere", Assert.Single(cli.Errors), StringComparison.Ordinal);
    }

    [Fact]
    public void GoToWithTwoNumbersFailsWithTheFormOfAPosition()
    {
        using CliRun cli = new();
        Scene.CreatePlayer(cli.Run.Get<World>(), new Transform());

        cli.Enter("go-to 1 2");

        Assert.Contains("x y z", Assert.Single(cli.Errors), StringComparison.Ordinal);
    }

    [Fact]
    public void GoToWithADomainAndAPositionOpensTheDomain()
    {
        using CliRun cli = new(Scene.Assets, Scene.Register);

        cli.Enter("go-to Yard 1 2 3");

        Assert.Equal(
            [new AssetHandle<Domain>(Scene.YardId)],
            cli.Run.Get<World>().Domains.Select(static domain => domain.Asset)
        );
    }

    [Fact]
    public void GoToMovesThePlayerToTheEntityWithTheId()
    {
        using CliRun cli = new();
        World world = cli.Run.Get<World>();
        Entity player = Scene.CreatePlayer(world, new Transform());
        Entity other = world.Entities.Create([new Transform { Position = new Vector3(1, 2, 3) }]);

        cli.Enter($"go-to {other.Id}");

        Assert.Equal(new Vector3(1, 2, 3), world.Entities.Get<Transform>(player).Position);
    }

    [Fact]
    public void GoToWithANumberOpensTheDomainWithThatIdWhenNoEntityHasIt()
    {
        using CliRun cli = new(Scene.Assets, Scene.Register);

        cli.Enter($"go-to {Scene.YardId}");

        Assert.Equal(
            [new AssetHandle<Domain>(Scene.YardId)],
            cli.Run.Get<World>().Domains.Select(static domain => domain.Asset)
        );
    }

    [Fact]
    public void GoToWithANumberOpensNoDomainWhenAnEntityHasThatId()
    {
        using CliRun cli = new(Scene.Assets, Scene.Register);
        World world = cli.Run.Get<World>();
        Scene.CreatePlayer(world, new Transform());
        Entity other = Enumerable
            .Range(0, (int)Scene.YardId)
            .Select(_ => world.Entities.Create([new Transform()]))
            .Single(static entity => (ulong)entity.Id == Scene.YardId);

        cli.Enter($"go-to {other.Id}");

        Assert.Empty(world.Domains);
    }

    [Fact]
    public void GoToMovesThePlayerToThePartOfThatName()
    {
        using CliRun cli = new(Scene.Assets, Scene.Register);
        cli.Enter("open Yard");
        World world = cli.Run.Get<World>();
        Entity crown = cli.Run.GetEntities()[1];
        world.Entities.Mutate<Transform>(crown).Position = new Vector3(1, 2, 3);
        Entity player = Scene.CreatePlayer(world, new Transform());

        cli.Enter("go-to Crown");

        Assert.Equal(new Vector3(1, 2, 3), world.Entities.Get<Transform>(player).Position);
    }
}
