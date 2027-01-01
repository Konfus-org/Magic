using System.Linq;
using System.Text.Json.Nodes;
using Magic.Resources.Components;
using Magic.Testing;
using Xunit;

namespace Magic.Tests.CLI.BuiltIn;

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

        Assert.Contains(nameof(Transform), cli.GetColumn("components", "type"));
    }

    [Fact]
    public void QueryComponentsPrintsTheFieldsOfEachComponent()
    {
        using CliRun cli = new();

        cli.Enter("query components");

        JsonNode? transform = (cli.LastResult?["components"] as JsonArray ?? []).First(row =>
            (string?)row?["type"] == nameof(Transform)
        );
        Assert.Equal(
            ["position", "rotation", "scale"],
            (transform?["fields"]?.AsArray() ?? []).Select(static field => (string?)field?["name"])
        );
    }
}
