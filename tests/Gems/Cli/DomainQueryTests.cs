using System.Linq;
using System.Text.Json.Nodes;
using Magic.Ecs.Components;
using Magic.Testing;
using Magic.Worlds;
using Xunit;

namespace Magic.Cli.Tests;

/// <summary>
/// <c>query domain</c> prints each entity of the world, with the name of the prefab part that placed it.
/// </summary>
public sealed class DomainQueryTests
{
    [Fact]
    public void QueryDomainPrintsEachEntityWithTheNameOfItsPart()
    {
        using CliRun cli = CreateRun();

        cli.Enter("query domain");

        Assert.Equal(["Crown", "Trunk"], GetNames(cli).Order());
    }

    [Fact]
    public void QueryDomainPrintsAnEntityThatNoDomainPlacedWithNoName()
    {
        using CliRun cli = CreateRun();
        cli.Run.Get<World>().Create([new Transform()]);

        cli.Enter("query domain");

        Assert.Contains(string.Empty, GetNames(cli));
    }

    [Fact]
    public void TheNamesOptionKeepsOnlyTheEntitiesWhoseNameStartsWithOneOfTheNames()
    {
        using CliRun cli = CreateRun();

        cli.Enter("query domain --names Tru");

        Assert.Equal(["Trunk"], GetNames(cli));
    }

    [Fact]
    public void ThePlacedOptionLeavesOutAnEntityThatNoDomainPlaced()
    {
        using CliRun cli = CreateRun();
        cli.Run.Get<World>().Create([new Transform()]);

        cli.Enter("query domain --placed");

        Assert.Equal(["Crown", "Trunk"], GetNames(cli).Order());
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
        CliRun cli = new(Scene.Register);
        Scene.Write(cli.Run);
        cli.Enter("open Yard");

        return cli;
    }

    private static string[] GetNames(CliRun cli) =>
        [.. (cli.LastResult?["entities"] as JsonArray ?? []).Select(row => (string?)row?["name"] ?? string.Empty)];
}
