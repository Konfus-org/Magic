using System.Linq;
using Magic.Ecs.Components;
using Magic.Testing;
using Magic.Worlds;
using Xunit;

namespace Magic.Tests.CLI.BuiltIn;

/// <summary>
/// <c>query domain</c> prints each entity of the world, with the name of the prefab part that placed it.
/// </summary>
[Collection<ArchWorlds>]
public sealed class DomainQueryTests
{
    [Fact]
    public void QueryDomainPrintsEachEntityWithTheNameOfItsPart()
    {
        using CliRun cli = CreateRun();

        cli.Enter("query domain");

        Assert.Equal(["Crown", "Trunk"], cli.GetColumn("entities", "name").Order());
    }

    [Fact]
    public void QueryDomainPrintsAnEntityThatNoDomainPlacedWithNoName()
    {
        using CliRun cli = CreateRun();
        cli.Run.Get<World>().Create([new Transform()]);

        cli.Enter("query domain");

        Assert.Contains(string.Empty, cli.GetColumn("entities", "name"));
    }

    [Fact]
    public void TheNamesOptionKeepsOnlyTheEntitiesWhoseNameStartsWithOneOfTheNames()
    {
        using CliRun cli = CreateRun();

        cli.Enter("query domain --names Tru");

        Assert.Equal(["Trunk"], cli.GetColumn("entities", "name"));
    }

    [Fact]
    public void ThePlacedOptionLeavesOutAnEntityThatNoDomainPlaced()
    {
        using CliRun cli = CreateRun();
        cli.Run.Get<World>().Create([new Transform()]);

        cli.Enter("query domain --placed");

        Assert.Equal(["Crown", "Trunk"], cli.GetColumn("entities", "name").Order());
    }

    [Fact]
    public void QueryDomainPrintsTheOpenDomainsOfTheProject()
    {
        using CliRun cli = CreateRun();

        cli.Enter("query domain");

        Assert.Equal(Scene.YardId, (ulong?)cli.LastResult?["project"]?["domains"]?[0]?["id"]);
    }

    // A run with the yard open: the two entities of its tree.
    private static CliRun CreateRun()
    {
        CliRun cli = new(Scene.Assets, Scene.Register);
        cli.Enter("open Yard");

        return cli;
    }
}
