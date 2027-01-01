using Magic.Media;
using Magic.Testing;
using Xunit;

namespace Magic.Tests.CLI.BuiltIn;

/// <summary>
/// <c>query asset</c> prints the id, the path and the type of an asset.
/// </summary>
public sealed class AssetQueryTests
{
    [Fact]
    public void QueryAssetFindsAnAssetByItsPath()
    {
        using CliRun cli = new();
        cli.Run.WriteAsset<Domain>("Tree.domain", 7, string.Empty);

        cli.Enter("query asset Tests/Tree.domain");

        Assert.Equal(7UL, (ulong?)cli.LastResult?["id"]);
    }

    [Fact]
    public void QueryAssetFindsAnAssetByTheNameOfItsFile()
    {
        using CliRun cli = new();
        cli.Run.WriteAsset<Domain>("Tree.domain", 7, string.Empty);

        cli.Enter("query asset Tree");

        Assert.Equal(7UL, (ulong?)cli.LastResult?["id"]);
    }

    [Fact]
    public void QueryAssetFindsAnAssetByItsId()
    {
        using CliRun cli = new();
        cli.Run.WriteAsset<Domain>("Tree.domain", 7, string.Empty);

        cli.Enter("query asset --id 7");

        Assert.Equal("Tests/Tree.domain", (string?)cli.LastResult?["path"]);
    }

    [Fact]
    public void QueryAssetPrintsTheTypeOfTheAsset()
    {
        using CliRun cli = new();
        cli.Run.WriteAsset<Domain>("Tree.domain", 7, string.Empty);

        cli.Enter("query asset --id 7");

        Assert.Equal(nameof(Domain), (string?)cli.LastResult?["type"]);
    }

    [Fact]
    public void QueryAssetOfAnIdThatTheRunDoesNotHaveFailsWithTheId()
    {
        using CliRun cli = new();

        cli.Enter("query asset --id 7");

        Assert.Contains("7", Assert.Single(cli.Errors), StringComparison.Ordinal);
    }
}
