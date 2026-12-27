using System.Text.Json.Nodes;
using Magic.Media;
using Magic.Testing;
using Xunit;

namespace Magic.Tests.CLI.BuiltIn;

/// <summary>
/// <c>import</c> copies a file into the project as an asset.
/// </summary>
public sealed class ImportCommandTests
{
    private const string Outside = "Downloads/Oak.prefab";

    [Fact]
    public void ImportCopiesTheFileIntoTheFolderOfTheProject()
    {
        using CliRun cli = new(Scene.Assets, Scene.Register);
        cli.Run.Files.WriteText(Outside, "oak");

        cli.Enter($"import {Outside}");

        Assert.Equal("oak"u8.ToArray(), cli.Run.Files.ReadBytes("Tests/Oak.prefab").Value);
    }

    [Fact]
    public void ImportPrintsThePathOfTheNewAsset()
    {
        using CliRun cli = new(Scene.Assets, Scene.Register);
        cli.Run.Files.WriteText(Outside, string.Empty);

        cli.Enter($"import {Outside}");

        Assert.Equal("Tests/Oak.prefab", (string?)cli.LastResult?["path"]);
    }

    [Fact]
    public void ImportGivesTheNewAssetTheTypeOfTheFilesWithItsExtension()
    {
        using CliRun cli = new(Scene.Assets, Scene.Register);
        cli.Run.Files.WriteText(Outside, string.Empty);

        cli.Enter($"import {Outside}");

        Assert.Equal(nameof(Prefab), (string?)cli.LastResult?["type"]);
    }

    [Fact]
    public void ImportIntoAFolderCopiesTheFileThere()
    {
        using CliRun cli = new(Scene.Assets, Scene.Register);
        cli.Run.Files.WriteText(Outside, "oak");

        cli.Enter($"import {Outside} Trees");

        Assert.Equal("oak"u8.ToArray(), cli.Run.Files.ReadBytes("Tests/Trees/Oak.prefab").Value);
    }

    [Fact]
    public void ImportOverAnAssetOfThatNameFailsWithItsPath()
    {
        using CliRun cli = new(Scene.Assets, Scene.Register);
        cli.Run.Files.WriteText("Downloads/Tree.prefab", string.Empty);

        cli.Enter("import Downloads/Tree.prefab");

        Assert.Contains("Tests/Tree.prefab", Assert.Single(cli.Errors), StringComparison.Ordinal);
    }

    [Fact]
    public void ImportOfAFileThatIsNotThereFailsWithItsPath()
    {
        using CliRun cli = new(Scene.Assets, Scene.Register);

        cli.Enter($"import {Outside}");

        Assert.Contains(Outside, Assert.Single(cli.Errors), StringComparison.Ordinal);
    }

    [Fact]
    public void ImportWithTheReplaceOptionKeepsTheIdOfTheAsset()
    {
        using CliRun cli = new(Scene.Assets, Scene.Register);
        cli.Run.Files.WriteText("Downloads/Tree.prefab", string.Empty);

        cli.Enter("import Downloads/Tree.prefab --replace");

        Assert.Equal(Scene.TreeId, (ulong?)cli.LastResult?["id"]);
    }

    [Fact]
    public void ImportWritesTheSettingsOfTheMetaOptionToTheSidecar()
    {
        // The type of a new file is that of the files with its extension.
        using CliRun cli = new([new TestAsset("Bark.png", 1, nameof(Texture))]);
        cli.Run.Files.WriteText("Downloads/Oak.png", string.Empty);

        cli.Enter("""import Downloads/Oak.png Textures --meta '{"usage": "mask"}'""");

        JsonNode? meta = JsonNode.Parse(cli.Run.Files.ReadBytes("Tests/Textures/Oak.png.meta").Value);
        Assert.Equal("mask", (string?)meta?["usage"]);
    }
}
