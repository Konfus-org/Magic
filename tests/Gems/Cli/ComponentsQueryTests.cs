using System.Linq;
using System.Text.Json.Nodes;
using Magic.Ecs.Components;
using Magic.Testing;
using Xunit;

namespace Magic.Cli.Tests;

/// <summary>
/// <c>query components</c> prints each component type that the run knows.
/// </summary>
public sealed class ComponentsQueryTests
{
    [Fact]
    public void QueryComponentsPrintsAComponentOfCore()
    {
        using CliRun cli = new();

        cli.Enter("query components");

        Assert.Contains(
            nameof(Transform),
            (cli.LastResult?["components"] as JsonArray ?? []).Select(row => (string?)row?["type"])
        );
    }

    [Fact]
    public void QueryComponentsPrintsTheFieldsOfEachComponent()
    {
        using CliRun cli = new();

        cli.Enter("query components");

        JsonNode? transform = (cli.LastResult?["components"] as JsonArray ?? []).First(row =>
            (string?)row?["type"] == nameof(Transform)
        );
        Assert.NotEmpty(transform?["fields"]?.AsArray() ?? []);
    }
}
