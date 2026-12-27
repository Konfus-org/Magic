using Magic.Ecs.Components;
using Magic.Testing;
using Magic.Worlds;
using Xunit;

namespace Magic.Tests.CLI.BuiltIn;

/// <summary>
/// <c>query world</c> prints the domains of the world and how many entities it holds.
/// </summary>
[Collection<ArchWorlds>]
public sealed class WorldQueryTests
{
    [Fact]
    public void QueryWorldPrintsHowManyEntitiesTheWorldHolds()
    {
        using CliRun cli = new();
        World world = cli.Run.Get<World>();
        world.Create([new Transform()]);
        world.Create([new Transform()]);

        cli.Enter("query world");

        Assert.Equal(2, (int?)cli.LastResult?["entities"]);
    }

    [Fact]
    public void QueryWorldPrintsNoDomainWhenNoneIsOpen()
    {
        using CliRun cli = new();

        cli.Enter("query world");

        Assert.Empty(cli.LastResult?["domains"]?.AsArray() ?? [null]);
    }
}
