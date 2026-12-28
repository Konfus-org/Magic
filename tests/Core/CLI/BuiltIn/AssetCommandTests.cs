using System.Text.Json.Nodes;
using Magic.Media;
using Magic.Testing;
using Xunit;

namespace Magic.Tests.CLI.BuiltIn;

/// <summary>
/// <c>new asset</c> makes the file of an asset from Magic's default asset of its type.
/// </summary>
public sealed class AssetCommandTests
{
    [Fact]
    public void NewAssetOverAFileThatExistsFailsWithItsPath()
    {
        using CliRun cli = new(Scene.Assets, Scene.Register);

        cli.Enter("new asset Tests/Tree.prefab");

        Assert.Contains("Tests/Tree.prefab", Assert.Single(cli.Errors), StringComparison.Ordinal);
    }

    [Fact]
    public void NewAssetOfATypeWithNoDefaultAssetFailsWithTheType()
    {
        using CliRun cli = new(Scene.Assets, Scene.Register);

        cli.Enter("new asset Tests/Oak.prefab");

        Assert.Contains(nameof(Prefab), Assert.Single(cli.Errors), StringComparison.Ordinal);
    }

    [Fact]
    public void NewAssetWritesTheValuesOfTheDefaultAsset()
    {
        using CliRun cli = CreateRunWithADefaultCurve();

        cli.Enter("new asset Tests/Ramp.curve");

        JsonNode? file = JsonNode.Parse(cli.Run.Files.ReadBytes("Tests/Ramp.curve").Value);
        Assert.Equal(2, (float?)file?["keys"]?[0]?["value"]);
    }

    [Fact]
    public void NewAssetPrintsThePathOfTheAsset()
    {
        using CliRun cli = CreateRunWithADefaultCurve();

        cli.Enter("new asset Tests/Ramp.curve");

        Assert.Equal("Tests/Ramp.curve", (string?)cli.LastResult?["path"]);
    }

    private static CliRun CreateRunWithADefaultCurve() =>
        new(
            new TestProject
            {
                BuiltIn =
                [
                    new TestAsset("Curves/Default.curve", 50, nameof(Curve), """{"keys":[{"at":1,"value":2}]}"""),
                ],
            }
        );
}
