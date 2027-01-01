using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using Magic.Ecs;
using Magic.Graphics.Output;
using Magic.Media;
using Magic.Resources.Components;
using Magic.Testing;
using Magic.Worlds;
using Xunit;

namespace Magic.Tests.CLI.BuiltIn;

/// <summary>
/// <c>query</c> with a path prints the value there: of a setting, of a category of settings or of an entity.
/// </summary>
public sealed class QueryCommandTests
{
    [Fact]
    public void QueryPrintsTheValueOfASetting()
    {
        using CliRun cli = new();
        cli.Run.Get<OutputSettings>().ColorBits = 6;

        cli.Enter("query Rendering.Output.ColorBits");

        Assert.Equal(6, (int?)cli.LastResult?["value"]);
    }

    [Fact]
    public void QueryPrintsEachSettingOfACategory()
    {
        using CliRun cli = new();

        cli.Enter("query Rendering.Output");

        Assert.Contains("Rendering.Output.ColorBits", cli.GetColumn("settings", "key"));
    }

    [Fact]
    public void QueryPrintsTheValueOfAnEntity()
    {
        using CliRun cli = new();
        Entity entity = cli.Run.Get<World>().Entities.Create([new Transform { Position = new Vector3(4, 0, 0) }]);

        cli.Enter($"query {entity.Id}.Transform.Position.X");

        Assert.Equal(4, (float?)cli.LastResult?["values"]?[0]?["value"]);
    }

    [Fact]
    public void QueryWritesItsAnswerToTheFileOfTheOutOption()
    {
        using CliRun cli = new();
        cli.Run.Get<OutputSettings>().ColorBits = 6;

        cli.Enter("query Rendering.Output.ColorBits --out Answer.json");

        Assert.Equal(6, (int?)JsonNode.Parse(Read(cli.Run, "Answer.json"))?["value"]);
    }

    [Fact]
    public void QueryWithTheOutOptionWritesNoResultToTheTerminal()
    {
        using CliRun cli = new();

        cli.Enter("query Rendering.Output.ColorBits --out Answer.json");

        Assert.Empty(cli.Terminal.Results);
    }

    [Fact]
    public void QueryOfAPathThatNamesNothingFailsWithThePath()
    {
        using CliRun cli = new();

        cli.Enter("query Nothing.At.All");

        Assert.Contains("Nothing.At.All", Assert.Single(cli.Errors), StringComparison.Ordinal);
    }

    [Fact]
    public void QueryPrintsTheValueOfAnAsset()
    {
        using CliRun cli = new();
        cli.Run.WriteAsset<Material>("Carpet.mat", 7, """{"shader":{"id":9},"transparency":"masked"}""");

        cli.Enter("query Tests/Carpet.mat.transparency");

        Assert.Equal("masked", (string?)cli.LastResult?["value"]);
    }

    [Fact]
    public void QueryPrintsAParamOfAMaterial()
    {
        using CliRun cli = new();
        cli.Run.WriteAsset<Material>("Carpet.mat", 7, """{"shader":{"id":9},"params":{"color":{"r":1}}}""");

        cli.Enter("query Tests/Carpet.mat.params.color.r");

        Assert.Equal(1, (float?)cli.LastResult?["value"]);
    }

    [Fact]
    public void QueryOfAParamThatTheMaterialDoesNotSetFailsWithTheParam()
    {
        using CliRun cli = new();
        cli.Run.WriteAsset<Material>("Carpet.mat", 7, """{"shader":{"id":9}}""");

        cli.Enter("query Tests/Carpet.mat.params.color");

        Assert.Contains("no entry color", Assert.Single(cli.Errors), StringComparison.Ordinal);
    }

    private static string Read(TestRun run, string file) =>
        Encoding.UTF8.GetString(run.Files.ReadBytes(file).Value ?? []);
}
