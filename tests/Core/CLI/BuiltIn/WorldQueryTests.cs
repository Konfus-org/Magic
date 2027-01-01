using Magic.Resources.Components;
using Magic.Testing;
using Magic.Worlds;
using Xunit;

namespace Magic.Tests.CLI.BuiltIn;

/// <summary>
/// <c>query world</c> prints the domains of the world and how many entities it holds.
/// </summary>
public sealed class WorldQueryTests
{
    [Fact]
    public void QueryWorldPrintsHowManyEntitiesTheWorldHolds()
    {
        using CliRun cli = new();
        World world = cli.Run.Get<World>();
        world.Entities.Create([new Transform()]);
        world.Entities.Create([new Transform()]);

        cli.Enter("query world");

        Assert.Equal(2, (int?)cli.LastResult?["entities"]);
    }

    [Fact]
    public void QueryWorldPrintsEachOpenDomain()
    {
        using CliRun cli = new(Scene.Assets, Scene.Register);
        cli.Enter("open Yard");

        cli.Enter("query world");

        Assert.Equal(["Tests/Yard.domain"], cli.GetColumn("domains", "path"));
    }
}
